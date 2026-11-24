using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using MarginDesktop.Contracts;

namespace MarginDesktop.WinSystem
{
    /// <summary>
    /// Zero-bundle native PP-OCRv6 engine powered by WinShun's installed ONNX Runtime (onnxruntime.dll)
    /// and PP-OCRv6_det_tiny.onnx + PP-OCRv6_rec_tiny.onnx models.
    /// Uses LoadLibraryExW(LOAD_WITH_ALTERED_SEARCH_PATH) so Windows 11's older System32\onnxruntime.dll
    /// is never loaded by mistake, disables CPU arena & thread spinning for minimal idle RAM/CPU,
    /// and reads the embedded UTF-8 "character" dictionary directly from ONNX metadata.
    /// </summary>
    internal sealed class PaddleOcrEngine : IDisposable
    {
        private const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x00000008;
        private const uint ORT_API_VERSION = 14;
        private const int ORT_LOGGING_LEVEL_ERROR = 3;
        private const int ORT_ENABLE_ALL = 99;
        private const int ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT = 1;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string lpLibFileName, IntPtr hFile, uint dwFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetApiBaseDelegate();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetApiDelegate(uint version);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetErrorMessageDelegate(IntPtr status);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtCreateEnvDelegate(int logLevel, [MarshalAs(UnmanagedType.LPStr)] string logId, out IntPtr env);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtCreateSessionOptionsDelegate(out IntPtr options);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtSessionOptionsFlagDelegate(IntPtr options);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtSetGraphOptLevelDelegate(IntPtr options, int level);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtSetThreadsDelegate(IntPtr options, int threads);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtAddSessionConfigEntryDelegate(
            IntPtr options,
            [MarshalAs(UnmanagedType.LPStr)] string configKey,
            [MarshalAs(UnmanagedType.LPStr)] string configValue);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtCreateSessionDelegate(
            IntPtr env,
            [MarshalAs(UnmanagedType.LPWStr)] string modelPath,
            IntPtr options,
            out IntPtr session);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtRunDelegate(
            IntPtr session,
            IntPtr runOptions,
            IntPtr[] inputNames,
            IntPtr[] inputs,
            UIntPtr inputLen,
            IntPtr[] outputNames,
            UIntPtr outputNamesLen,
            IntPtr[] outputs);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtSessionGetIoNameDelegate(IntPtr session, UIntPtr index, IntPtr allocator, out IntPtr namePtr);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtCreateTensorWithDataDelegate(
            IntPtr memInfo,
            IntPtr pData,
            UIntPtr pDataByteLen,
            long[] shape,
            UIntPtr shapeLen,
            int elementType,
            out IntPtr outValue);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetTensorMutableDataDelegate(IntPtr value, out IntPtr outPtr);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetTensorTypeAndShapeDelegate(IntPtr value, out IntPtr outInfo);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetDimensionsCountDelegate(IntPtr info, out UIntPtr outCount);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetDimensionsDelegate(IntPtr info, long[] dims, UIntPtr dimsLen);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtCreateCpuMemoryInfoDelegate(int allocType, int memType, out IntPtr outMemInfo);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetAllocatorWithDefaultOptionsDelegate(out IntPtr outAlloc);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtAllocatorFreeDelegate(IntPtr alloc, IntPtr ptr);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtSessionGetModelMetadataDelegate(IntPtr session, out IntPtr outMeta);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtModelMetadataLookupDelegate(
            IntPtr meta,
            IntPtr alloc,
            [MarshalAs(UnmanagedType.LPStr)] string key,
            out IntPtr outValue);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void OrtReleaseDelegate(IntPtr ptr);

        private sealed class RecognizedPiece
        {
            public PhysicalRect Bounds;
            public string Text;
            public float Score;
        }

        private readonly object _inferLock = new object();
        private bool _initAttempted;
        private bool _available;
        private bool _disposed;

        private IntPtr _hModule;
        private IntPtr _env;
        private IntPtr _memInfo;
        private IntPtr _defaultAlloc;
        private IntPtr _detSession;
        private IntPtr _recSession;
        private IntPtr _detInNameAnsi;
        private IntPtr _detOutNameAnsi;
        private IntPtr _recInNameAnsi;
        private IntPtr _recOutNameAnsi;
        private string[] _vocab;

        private OrtGetErrorMessageDelegate _fnGetErrorMessage;
        private OrtRunDelegate _fnRun;
        private OrtCreateTensorWithDataDelegate _fnCreateTensor;
        private OrtGetTensorMutableDataDelegate _fnGetTensorData;
        private OrtGetTensorTypeAndShapeDelegate _fnGetShapeInfo;
        private OrtGetDimensionsCountDelegate _fnGetDimsCount;
        private OrtGetDimensionsDelegate _fnGetDims;
        private OrtReleaseDelegate _fnReleaseEnv;
        private OrtReleaseDelegate _fnReleaseStatus;
        private OrtReleaseDelegate _fnReleaseMemInfo;
        private OrtReleaseDelegate _fnReleaseSession;
        private OrtReleaseDelegate _fnReleaseValue;
        private OrtReleaseDelegate _fnReleaseShapeInfo;

        public bool IsAvailable
        {
            get
            {
                string dllPath;
                string detPath;
                string recPath;
                return TryResolveWinShunOcrFiles(out dllPath, out detPath, out recPath);
            }
        }

        public static bool TryResolveWinShunOcrFiles(out string ortDllPath, out string detModelPath, out string recModelPath)
        {
            ortDllPath = null;
            detModelPath = null;
            recModelPath = null;

            var candidateRoots = new List<string>();

            string envOverride = Environment.GetEnvironmentVariable("MARGIN_DESKTOP_WINSHUN_DIR");
            if (!string.IsNullOrWhiteSpace(envOverride))
            {
                candidateRoots.Add(envOverride.Trim());
            }

            // 1. %LOCALAPPDATA%\WinShun\components\<ver>\ with .ready marker (newest version first)
            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(localAppData))
                {
                    string compRoot = Path.Combine(localAppData, @"WinShun\components");
                    if (Directory.Exists(compRoot))
                    {
                        string[] subDirs = Directory.GetDirectories(compRoot);
                        Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
                        for (int i = subDirs.Length - 1; i >= 0; i--)
                        {
                            if (File.Exists(Path.Combine(subDirs[i], ".ready")))
                            {
                                candidateRoots.Add(subDirs[i]);
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            // 2. Standard WinShun installation directories
            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(progFiles))
            {
                candidateRoots.Add(Path.Combine(progFiles, "WinShun"));
            }
            candidateRoots.Add(@"C:\Program Files\WinShun");

            try
            {
                string localProg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\WinShun");
                candidateRoots.Add(localProg);
            }
            catch
            {
            }

            for (int i = 0; i < candidateRoots.Count; i++)
            {
                string root = candidateRoots[i];
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;

                string dll = Path.Combine(root, "onnxruntime.dll");
                string det = Path.Combine(root, @"ocr\PP-OCRv6_det_tiny.onnx");
                string rec = Path.Combine(root, @"ocr\PP-OCRv6_rec_tiny.onnx");
                if (IsNonEmptyFile(dll) && IsNonEmptyFile(det) && IsNonEmptyFile(rec))
                {
                    ortDllPath = dll;
                    detModelPath = det;
                    recModelPath = rec;
                    return true;
                }
            }

            return false;
        }

        private static bool IsNonEmptyFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                return new FileInfo(path).Length > 1024;
            }
            catch
            {
                return false;
            }
        }

        public OcrRecognitionResultDto TryRecognizePng(byte[] pngBytes, CancellationToken ct)
        {
            if (pngBytes == null || pngBytes.Length == 0 || _disposed)
            {
                return null;
            }

            var sw = Stopwatch.StartNew();
            lock (_inferLock)
            {
                if (_disposed) return null;
                if (!_initAttempted)
                {
                    _initAttempted = true;
                    _available = InitializeLocked();
                }
                if (!_available)
                {
                    return null;
                }

                ct.ThrowIfCancellationRequested();
                using (Bitmap whiteRgb = DecodePngOntoWhiteRgb24(pngBytes))
                {
                    if (whiteRgb == null || whiteRgb.Width < 2 || whiteRgb.Height < 2)
                    {
                        return null;
                    }

                    List<PhysicalRect> boxes = DetectTextBoxesLocked(whiteRgb, ct);
                    if (boxes.Count == 0 && whiteRgb.Height <= 96 && whiteRgb.Width >= 12)
                    {
                        // Single-line tight crop fallback
                        boxes.Add(new PhysicalRect(0, 0, whiteRgb.Width, whiteRgb.Height));
                    }

                    var pieces = new List<RecognizedPiece>(boxes.Count);
                    for (int i = 0; i < boxes.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        RecognizedPiece piece = RecognizeBoxLocked(whiteRgb, boxes[i]);
                        if (piece != null && !string.IsNullOrWhiteSpace(piece.Text))
                        {
                            pieces.Add(piece);
                        }
                    }

                    List<OcrLineDto> lines = AssembleLines(pieces);
                    var fullLines = new List<string>(lines.Count);
                    for (int i = 0; i < lines.Count; i++)
                    {
                        if (!string.IsNullOrWhiteSpace(lines[i].Text))
                        {
                            fullLines.Add(lines[i].Text);
                        }
                    }

                    string finalText = string.Join("\n", fullLines.ToArray()).Trim();
                    sw.Stop();

                    return new OcrRecognitionResultDto
                    {
                        Ok = true,
                        IsEmpty = string.IsNullOrWhiteSpace(finalText),
                        Text = finalText,
                        LanguageTag = "pp-ocrv6",
                        ElapsedMs = (int)sw.ElapsedMilliseconds,
                        Lines = lines
                    };
                }
            }
        }

        private bool InitializeLocked()
        {
            IntPtr opts = IntPtr.Zero;
            OrtReleaseDelegate fnReleaseOpts = null;
            try
            {
                string dllPath;
                string detPath;
                string recPath;
                if (!TryResolveWinShunOcrFiles(out dllPath, out detPath, out recPath))
                {
                    return false;
                }

                _hModule = LoadLibraryExW(dllPath, IntPtr.Zero, LOAD_WITH_ALTERED_SEARCH_PATH);
                if (_hModule == IntPtr.Zero) return false;

                IntPtr pGetApiBase = GetProcAddress(_hModule, "OrtGetApiBase");
                if (pGetApiBase == IntPtr.Zero) return false;

                var fnGetApiBase = (OrtGetApiBaseDelegate)Marshal.GetDelegateForFunctionPointer(pGetApiBase, typeof(OrtGetApiBaseDelegate));
                IntPtr apiBase = fnGetApiBase();
                if (apiBase == IntPtr.Zero) return false;

                IntPtr pGetApi = Marshal.ReadIntPtr(apiBase, 0);
                var fnGetApi = (OrtGetApiDelegate)Marshal.GetDelegateForFunctionPointer(pGetApi, typeof(OrtGetApiDelegate));
                IntPtr api = fnGetApi(ORT_API_VERSION);
                if (api == IntPtr.Zero) return false;

                _fnGetErrorMessage = GetSlot<OrtGetErrorMessageDelegate>(api, 2);
                var fnCreateEnv = GetSlot<OrtCreateEnvDelegate>(api, 3);
                var fnCreateSession = GetSlot<OrtCreateSessionDelegate>(api, 7);
                _fnRun = GetSlot<OrtRunDelegate>(api, 9);
                var fnCreateOpts = GetSlot<OrtCreateSessionOptionsDelegate>(api, 10);
                var fnDisableMemPattern = GetSlot<OrtSessionOptionsFlagDelegate>(api, 17);
                var fnDisableCpuArena = GetSlot<OrtSessionOptionsFlagDelegate>(api, 19);
                var fnSetOptLevel = GetSlot<OrtSetGraphOptLevelDelegate>(api, 23);
                var fnSetIntraThreads = GetSlot<OrtSetThreadsDelegate>(api, 24);
                var fnSetInterThreads = GetSlot<OrtSetThreadsDelegate>(api, 25);
                var fnGetInputName = GetSlot<OrtSessionGetIoNameDelegate>(api, 36);
                var fnGetOutputName = GetSlot<OrtSessionGetIoNameDelegate>(api, 37);
                _fnCreateTensor = GetSlot<OrtCreateTensorWithDataDelegate>(api, 49);
                _fnGetTensorData = GetSlot<OrtGetTensorMutableDataDelegate>(api, 51);
                _fnGetDimsCount = GetSlot<OrtGetDimensionsCountDelegate>(api, 61);
                _fnGetDims = GetSlot<OrtGetDimensionsDelegate>(api, 62);
                _fnGetShapeInfo = GetSlot<OrtGetTensorTypeAndShapeDelegate>(api, 65);
                var fnCreateCpuMemInfo = GetSlot<OrtCreateCpuMemoryInfoDelegate>(api, 69);
                var fnAllocFree = GetSlot<OrtAllocatorFreeDelegate>(api, 76);
                var fnGetDefaultAlloc = GetSlot<OrtGetAllocatorWithDefaultOptionsDelegate>(api, 78);
                _fnReleaseEnv = GetSlot<OrtReleaseDelegate>(api, 92);
                _fnReleaseStatus = GetSlot<OrtReleaseDelegate>(api, 93);
                _fnReleaseMemInfo = GetSlot<OrtReleaseDelegate>(api, 94);
                _fnReleaseSession = GetSlot<OrtReleaseDelegate>(api, 95);
                _fnReleaseValue = GetSlot<OrtReleaseDelegate>(api, 96);
                _fnReleaseShapeInfo = GetSlot<OrtReleaseDelegate>(api, 99);
                fnReleaseOpts = GetSlot<OrtReleaseDelegate>(api, 100);
                var fnGetMetadata = GetSlot<OrtSessionGetModelMetadataDelegate>(api, 111);
                var fnLookupMeta = GetSlot<OrtModelMetadataLookupDelegate>(api, 116);
                var fnReleaseMeta = GetSlot<OrtReleaseDelegate>(api, 118);
                var fnAddConfig = GetSlot<OrtAddSessionConfigEntryDelegate>(api, 130);

                CheckOrt(fnCreateEnv(ORT_LOGGING_LEVEL_ERROR, "MarginPPOCRv6", out _env));
                CheckOrt(fnCreateCpuMemInfo(0, 0, out _memInfo));
                CheckOrt(fnGetDefaultAlloc(out _defaultAlloc));

                CheckOrt(fnCreateOpts(out opts));
                CheckOrt(fnDisableMemPattern(opts));
                CheckOrt(fnDisableCpuArena(opts));
                CheckOrt(fnSetOptLevel(opts, ORT_ENABLE_ALL));
                int intraThreads = Math.Max(1, Math.Min(4, Environment.ProcessorCount));
                CheckOrt(fnSetIntraThreads(opts, intraThreads));
                CheckOrt(fnSetInterThreads(opts, 1));
                CheckOrt(fnAddConfig(opts, "session.intra_op.allow_spinning", "0"));
                CheckOrt(fnAddConfig(opts, "session.inter_op.allow_spinning", "0"));

                CheckOrt(fnCreateSession(_env, detPath, opts, out _detSession));
                CheckOrt(fnCreateSession(_env, recPath, opts, out _recSession));

                _detInNameAnsi = Marshal.StringToHGlobalAnsi(ReadIoName(_detSession, fnGetInputName, fnAllocFree));
                _detOutNameAnsi = Marshal.StringToHGlobalAnsi(ReadIoName(_detSession, fnGetOutputName, fnAllocFree));
                _recInNameAnsi = Marshal.StringToHGlobalAnsi(ReadIoName(_recSession, fnGetInputName, fnAllocFree));
                _recOutNameAnsi = Marshal.StringToHGlobalAnsi(ReadIoName(_recSession, fnGetOutputName, fnAllocFree));

                // Load embedded "character" dictionary from rec ONNX metadata
                IntPtr meta = IntPtr.Zero;
                IntPtr pChars = IntPtr.Zero;
                try
                {
                    CheckOrt(fnGetMetadata(_recSession, out meta));
                    CheckOrt(fnLookupMeta(meta, _defaultAlloc, "character", out pChars));
                    string rawChars = ReadUtf8NullTerminated(pChars);
                    if (string.IsNullOrEmpty(rawChars)) return false;

                    string[] lines = rawChars.Split('\n');
                    int count = lines.Length;
                    while (count > 0 && (lines[count - 1] == "" || lines[count - 1] == "\r"))
                    {
                        count--;
                    }

                    // Index 0 = CTC blank, 1..count = dictionary tokens, count+1 = " " space
                    _vocab = new string[count + 2];
                    _vocab[0] = "";
                    for (int i = 0; i < count; i++)
                    {
                        _vocab[i + 1] = lines[i].TrimEnd('\r');
                    }
                    _vocab[count + 1] = " ";
                }
                finally
                {
                    if (pChars != IntPtr.Zero) { try { fnAllocFree(_defaultAlloc, pChars); } catch { } }
                    if (meta != IntPtr.Zero) { try { fnReleaseMeta(meta); } catch { } }
                }

                return _vocab != null && _vocab.Length > 1000;
            }
            catch
            {
                ReleaseNativeResourcesLocked();
                return false;
            }
            finally
            {
                if (opts != IntPtr.Zero && fnReleaseOpts != null)
                {
                    try { fnReleaseOpts(opts); } catch { }
                }
            }
        }

        private string ReadIoName(IntPtr session, OrtSessionGetIoNameDelegate fnGet, OrtAllocatorFreeDelegate fnFree)
        {
            IntPtr pName = IntPtr.Zero;
            try
            {
                CheckOrt(fnGet(session, (UIntPtr)0, _defaultAlloc, out pName));
                return ReadUtf8NullTerminated(pName);
            }
            finally
            {
                if (pName != IntPtr.Zero)
                {
                    try { fnFree(_defaultAlloc, pName); } catch { }
                }
            }
        }

        private static T GetSlot<T>(IntPtr api, int slotIndex) where T : class
        {
            IntPtr fnPtr = Marshal.ReadIntPtr(api, slotIndex * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer(fnPtr, typeof(T)) as T;
        }

        private void CheckOrt(IntPtr status)
        {
            if (status == IntPtr.Zero) return;
            string msg = "ONNX Runtime error";
            try
            {
                if (_fnGetErrorMessage != null)
                {
                    IntPtr pMsg = _fnGetErrorMessage(status);
                    msg = ReadUtf8NullTerminated(pMsg);
                }
            }
            finally
            {
                if (_fnReleaseStatus != null)
                {
                    _fnReleaseStatus(status);
                }
            }
            throw new InvalidOperationException(msg);
        }

        private static string ReadUtf8NullTerminated(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return string.Empty;
            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0)
            {
                len++;
            }
            if (len == 0) return string.Empty;
            var buf = new byte[len];
            Marshal.Copy(ptr, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }

        private static Bitmap DecodePngOntoWhiteRgb24(byte[] pngBytes)
        {
            using (var ms = new MemoryStream(pngBytes, false))
            using (Image img = Image.FromStream(ms, false, false))
            {
                var rgb = new Bitmap(img.Width, img.Height, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(rgb))
                {
                    g.Clear(Color.White);
                    g.CompositingMode = CompositingMode.SourceOver;
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(img, new Rectangle(0, 0, img.Width, img.Height));
                }
                return rgb;
            }
        }

        private List<PhysicalRect> DetectTextBoxesLocked(Bitmap origBmp, CancellationToken ct)
        {
            int origW = origBmp.Width;
            int origH = origBmp.Height;

            double scale = 1.0;
            int minSide = Math.Min(origW, origH);
            if (minSide < 30)
            {
                scale = 30.0 / minSide;
            }
            int maxScaled = (int)Math.Round(Math.Max(origW, origH) * scale);
            if (maxScaled > 2000)
            {
                scale = 2000.0 / Math.Max(origW, origH);
            }

            int workW = Math.Max(1, (int)Math.Round(origW * scale));
            int workH = Math.Max(1, (int)Math.Round(origH * scale));

            int padY = 0;
            if (workH <= 30 || workW > 8 * workH)
            {
                int targetH = Math.Max(workW / 8, 30) * 2;
                padY = Math.Max(0, Math.Abs(targetH - workH) / 2);
            }
            int paddedH = workH + padY * 2;

            int detW = Math.Max(32, ((int)Math.Round(workW / 32.0)) * 32);
            int detH = Math.Max(32, ((int)Math.Round(paddedH / 32.0)) * 32);

            float[] inputData = new float[3 * detH * detW];
            using (var detBmp = new Bitmap(detW, detH, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(detBmp))
                {
                    g.Clear(Color.Black);
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    float dstTop = (float)(padY * (double)detH / paddedH);
                    float dstHeight = (float)(workH * (double)detH / paddedH);
                    g.DrawImage(origBmp, new RectangleF(0f, dstTop, detW, dstHeight), new RectangleF(0f, 0f, origW, origH), GraphicsUnit.Pixel);
                }

                FillBgrPlanarNormalized(detBmp, inputData, detW, detH, detW);
            }

            ct.ThrowIfCancellationRequested();

            float[] probMap;
            long[] outDims;
            RunSingleTensorLocked(
                _detSession,
                _detInNameAnsi,
                _detOutNameAnsi,
                inputData,
                new long[] { 1, 3, detH, detW },
                out probMap,
                out outDims);

            return ExtractDbNetBoxes(probMap, detW, detH, workW, paddedH, padY, scale, origW, origH);
        }

        private static List<PhysicalRect> ExtractDbNetBoxes(
            float[] prob,
            int detW,
            int detH,
            int workW,
            int paddedH,
            int padY,
            double scale,
            int origW,
            int origH)
        {
            var result = new List<PhysicalRect>();
            int total = detW * detH;
            if (prob == null || prob.Length < total) return result;

            var mask = new byte[total];
            for (int y = 0; y < detH; y++)
            {
                int rowOff = y * detW;
                int prevRowOff = (y > 0 ? (y - 1) : 0) * detW;
                for (int x = 0; x < detW; x++)
                {
                    int xm1 = x > 0 ? (x - 1) : 0;
                    if (prob[rowOff + x] > 0.3f ||
                        prob[rowOff + xm1] > 0.3f ||
                        prob[prevRowOff + x] > 0.3f ||
                        prob[prevRowOff + xm1] > 0.3f)
                    {
                        mask[rowOff + x] = 1;
                    }
                }
            }

            var queue = new int[total];
            int[] dx8 = new int[] { -1, 0, 1, -1, 1, -1, 0, 1 };
            int[] dy8 = new int[] { -1, -1, -1, 0, 0, 1, 1, 1 };

            for (int idx = 0; idx < total; idx++)
            {
                if (mask[idx] != 1) continue;

                mask[idx] = 2;
                int head = 0;
                int tail = 0;
                queue[tail++] = idx;

                int minX = idx % detW;
                int maxX = minX;
                int minY = idx / detW;
                int maxY = minY;
                double sumProb = 0.0;
                int count = 0;

                while (head < tail)
                {
                    int cur = queue[head++];
                    int cx = cur % detW;
                    int cy = cur / detW;

                    if (cx < minX) minX = cx;
                    if (cx > maxX) maxX = cx;
                    if (cy < minY) minY = cy;
                    if (cy > maxY) maxY = cy;
                    sumProb += prob[cur];
                    count++;

                    for (int d = 0; d < 8; d++)
                    {
                        int nx = cx + dx8[d];
                        int ny = cy + dy8[d];
                        if (nx >= 0 && nx < detW && ny >= 0 && ny < detH)
                        {
                            int nIdx = ny * detW + nx;
                            if (mask[nIdx] == 1)
                            {
                                mask[nIdx] = 2;
                                queue[tail++] = nIdx;
                            }
                        }
                    }
                }

                int bw = maxX - minX + 1;
                int bh = maxY - minY + 1;
                if (bw < 3 || bh < 3 || count < 6)
                {
                    continue;
                }

                double meanScore = sumProb / count;
                if (meanScore < 0.45)
                {
                    continue;
                }

                double grow = ((double)bw * bh * 1.65) / (2.0 * (bw + bh));
                double ux0 = (minX - grow) * ((double)workW / detW) / scale;
                double ux1 = (maxX + 1 + grow) * ((double)workW / detW) / scale;
                double uy0 = (((minY - grow) * ((double)paddedH / detH)) - padY) / scale;
                double uy1 = (((maxY + 1 + grow) * ((double)paddedH / detH)) - padY) / scale;

                int rx0 = Clamp((int)Math.Floor(ux0) - 2, 0, origW - 1);
                int rx1 = Clamp((int)Math.Ceiling(ux1) + 2, rx0 + 1, origW);
                int ry0 = Clamp((int)Math.Floor(uy0) - 1, 0, origH - 1);
                int ry1 = Clamp((int)Math.Ceiling(uy1) + 1, ry0 + 1, origH);

                if ((rx1 - rx0) >= 4 && (ry1 - ry0) >= 4)
                {
                    result.Add(new PhysicalRect(rx0, ry0, rx1, ry1));
                }
            }

            result.Sort(delegate(PhysicalRect a, PhysicalRect b)
            {
                int overlap = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
                int minH = Math.Max(1, Math.Min(a.Height, b.Height));
                if (overlap >= minH / 2)
                {
                    return a.Left.CompareTo(b.Left);
                }
                return a.Top.CompareTo(b.Top);
            });

            return result;
        }

        private RecognizedPiece RecognizeBoxLocked(Bitmap origBmp, PhysicalRect box)
        {
            int cropW = box.Width;
            int cropH = box.Height;
            if (cropW <= 0 || cropH <= 0) return null;

            using (var crop = new Bitmap(cropW, cropH, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(crop))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(origBmp, new Rectangle(0, 0, cropW, cropH), new Rectangle(box.Left, box.Top, cropW, cropH), GraphicsUnit.Pixel);
                }

                if (cropH >= 1.5 * cropW && cropH > 36)
                {
                    crop.RotateFlip(RotateFlipType.Rotate270FlipNone);
                    cropW = crop.Width;
                    cropH = crop.Height;
                }

                int usedW = Math.Max(1, Math.Min(3200, (int)Math.Ceiling(48.0 * cropW / cropH)));
                int tensorW = Math.Max(320, usedW);

                float[] recInput = new float[3 * 48 * tensorW];
                using (var lineBmp = new Bitmap(usedW, 48, PixelFormat.Format24bppRgb))
                {
                    using (Graphics g2 = Graphics.FromImage(lineBmp))
                    {
                        g2.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g2.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g2.DrawImage(crop, new Rectangle(0, 0, usedW, 48), new Rectangle(0, 0, cropW, cropH), GraphicsUnit.Pixel);
                    }

                    FillBgrPlanarNormalized(lineBmp, recInput, usedW, 48, tensorW);
                }

                float[] logits;
                long[] dims;
                RunSingleTensorLocked(
                    _recSession,
                    _recInNameAnsi,
                    _recOutNameAnsi,
                    recInput,
                    new long[] { 1, 3, 48, tensorW },
                    out logits,
                    out dims);

                if (logits == null || dims == null || dims.Length < 3)
                {
                    return null;
                }

                int timeSteps = (int)dims[1];
                int numClasses = (int)dims[2];
                if (timeSteps <= 0 || numClasses <= 1) return null;

                var sb = new StringBuilder(timeSteps);
                int prevIdx = 0;
                double scoreSum = 0.0;
                int tokenCount = 0;

                for (int t = 0; t < timeSteps; t++)
                {
                    int baseOff = t * numClasses;
                    int bestIdx = 0;
                    float bestVal = logits[baseOff];
                    for (int c = 1; c < numClasses; c++)
                    {
                        float v = logits[baseOff + c];
                        if (v > bestVal)
                        {
                            bestVal = v;
                            bestIdx = c;
                        }
                    }

                    if (bestIdx > 0 && bestIdx != prevIdx && bestIdx < _vocab.Length)
                    {
                        sb.Append(_vocab[bestIdx]);
                        scoreSum += bestVal;
                        tokenCount++;
                    }
                    prevIdx = bestIdx;
                }

                if (tokenCount == 0) return null;
                float meanScore = (float)(scoreSum / tokenCount);
                if (meanScore < 0.50f) return null;

                string text = sb.ToString().Trim();
                if (text.Length == 0) return null;

                return new RecognizedPiece
                {
                    Bounds = box,
                    Text = text,
                    Score = meanScore
                };
            }
        }

        private static void FillBgrPlanarNormalized(Bitmap bmp, float[] dst, int copyW, int copyH, int dstStrideW)
        {
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, copyW, copyH), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stride = bd.Stride;
                int rawBytesLen = Math.Abs(stride) * copyH;
                var raw = new byte[rawBytesLen];
                Marshal.Copy(bd.Scan0, raw, 0, rawBytesLen);

                int planeSize = copyH * dstStrideW;
                const float inv127_5 = 1.0f / 127.5f;

                for (int y = 0; y < copyH; y++)
                {
                    int srcRow = y * Math.Abs(stride);
                    int dstRow = y * dstStrideW;
                    for (int x = 0; x < copyW; x++)
                    {
                        int p = srcRow + x * 3;
                        int d = dstRow + x;
                        dst[d] = raw[p] * inv127_5 - 1.0f;                     // Plane 0: B
                        dst[planeSize + d] = raw[p + 1] * inv127_5 - 1.0f;     // Plane 1: G
                        dst[2 * planeSize + d] = raw[p + 2] * inv127_5 - 1.0f; // Plane 2: R
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }

        private void RunSingleTensorLocked(
            IntPtr session,
            IntPtr inNameAnsi,
            IntPtr outNameAnsi,
            float[] inputBuffer,
            long[] inputShape,
            out float[] outputBuffer,
            out long[] outputShape)
        {
            outputBuffer = null;
            outputShape = null;

            GCHandle pin = GCHandle.Alloc(inputBuffer, GCHandleType.Pinned);
            IntPtr inTensor = IntPtr.Zero;
            IntPtr outTensor = IntPtr.Zero;
            IntPtr shapeInfo = IntPtr.Zero;
            try
            {
                UIntPtr byteLen = (UIntPtr)((ulong)inputBuffer.Length * sizeof(float));
                CheckOrt(_fnCreateTensor(
                    _memInfo,
                    pin.AddrOfPinnedObject(),
                    byteLen,
                    inputShape,
                    (UIntPtr)inputShape.Length,
                    ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT,
                    out inTensor));

                IntPtr[] inNames = new IntPtr[] { inNameAnsi };
                IntPtr[] inVals = new IntPtr[] { inTensor };
                IntPtr[] outNames = new IntPtr[] { outNameAnsi };
                IntPtr[] outVals = new IntPtr[] { IntPtr.Zero };

                CheckOrt(_fnRun(session, IntPtr.Zero, inNames, inVals, (UIntPtr)1, outNames, (UIntPtr)1, outVals));
                outTensor = outVals[0];

                CheckOrt(_fnGetShapeInfo(outTensor, out shapeInfo));
                UIntPtr dimCount;
                CheckOrt(_fnGetDimsCount(shapeInfo, out dimCount));
                int nDims = (int)dimCount.ToUInt32();
                outputShape = new long[nDims];
                CheckOrt(_fnGetDims(shapeInfo, outputShape, dimCount));

                long totalElems = 1;
                for (int i = 0; i < nDims; i++)
                {
                    totalElems *= Math.Max(1L, outputShape[i]);
                }

                IntPtr outDataPtr;
                CheckOrt(_fnGetTensorData(outTensor, out outDataPtr));
                outputBuffer = new float[(int)totalElems];
                Marshal.Copy(outDataPtr, outputBuffer, 0, (int)totalElems);
            }
            finally
            {
                if (shapeInfo != IntPtr.Zero && _fnReleaseShapeInfo != null) _fnReleaseShapeInfo(shapeInfo);
                if (outTensor != IntPtr.Zero && _fnReleaseValue != null) _fnReleaseValue(outTensor);
                if (inTensor != IntPtr.Zero && _fnReleaseValue != null) _fnReleaseValue(inTensor);
                if (pin.IsAllocated) pin.Free();
            }
        }

        private static List<OcrLineDto> AssembleLines(List<RecognizedPiece> pieces)
        {
            var result = new List<OcrLineDto>();
            if (pieces == null || pieces.Count == 0) return result;

            var groups = new List<List<RecognizedPiece>>();
            for (int i = 0; i < pieces.Count; i++)
            {
                RecognizedPiece cur = pieces[i];
                int matchedIdx = -1;
                for (int g = 0; g < groups.Count; g++)
                {
                    PhysicalRect gBounds = ComputeGroupBounds(groups[g]);
                    int overlap = Math.Min(gBounds.Bottom, cur.Bounds.Bottom) - Math.Max(gBounds.Top, cur.Bounds.Top);
                    int minH = Math.Max(1, Math.Min(gBounds.Height, cur.Bounds.Height));
                    if (overlap * 2 >= minH)
                    {
                        matchedIdx = g;
                        break;
                    }
                }

                if (matchedIdx >= 0)
                {
                    groups[matchedIdx].Add(cur);
                }
                else
                {
                    var nextGroup = new List<RecognizedPiece>();
                    nextGroup.Add(cur);
                    groups.Add(nextGroup);
                }
            }

            groups.Sort(delegate(List<RecognizedPiece> a, List<RecognizedPiece> b)
            {
                return ComputeGroupBounds(a).Top.CompareTo(ComputeGroupBounds(b).Top);
            });

            for (int g = 0; g < groups.Count; g++)
            {
                List<RecognizedPiece> row = groups[g];
                row.Sort(delegate(RecognizedPiece a, RecognizedPiece b) { return a.Bounds.Left.CompareTo(b.Bounds.Left); });

                var sb = new StringBuilder();
                for (int i = 0; i < row.Count; i++)
                {
                    string txt = row[i].Text;
                    if (string.IsNullOrEmpty(txt)) continue;
                    if (sb.Length > 0)
                    {
                        char prevChar = sb[sb.Length - 1];
                        char nextChar = txt[0];
                        int gap = row[i].Bounds.Left - row[i - 1].Bounds.Right;
                        int minH = Math.Min(row[i - 1].Bounds.Height, row[i].Bounds.Height);
                        bool omitSpace = IsSpacelessCjk(prevChar) && IsSpacelessCjk(nextChar) && gap < minH;
                        if (!omitSpace)
                        {
                            sb.Append(' ');
                        }
                    }
                    sb.Append(txt);
                }

                result.Add(new OcrLineDto
                {
                    Text = sb.ToString().Trim(),
                    Bounds = ComputeGroupBounds(row)
                });
            }

            return result;
        }

        private static PhysicalRect ComputeGroupBounds(List<RecognizedPiece> group)
        {
            int l = group[0].Bounds.Left;
            int t = group[0].Bounds.Top;
            int r = group[0].Bounds.Right;
            int b = group[0].Bounds.Bottom;
            for (int i = 1; i < group.Count; i++)
            {
                if (group[i].Bounds.Left < l) l = group[i].Bounds.Left;
                if (group[i].Bounds.Top < t) t = group[i].Bounds.Top;
                if (group[i].Bounds.Right > r) r = group[i].Bounds.Right;
                if (group[i].Bounds.Bottom > b) b = group[i].Bounds.Bottom;
            }
            return new PhysicalRect(l, t, r, b);
        }

        private static bool IsSpacelessCjk(char c)
        {
            return (c >= '\u2E80' && c <= '\u9FFF') ||
                   (c >= '\uF900' && c <= '\uFAFF') ||
                   (c >= '\uFF00' && c <= '\uFFEF') ||
                   char.IsSurrogate(c);
        }

        private static int Clamp(int v, int lo, int hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        private void ReleaseNativeResourcesLocked()
        {
            if (_detInNameAnsi != IntPtr.Zero) { Marshal.FreeHGlobal(_detInNameAnsi); _detInNameAnsi = IntPtr.Zero; }
            if (_detOutNameAnsi != IntPtr.Zero) { Marshal.FreeHGlobal(_detOutNameAnsi); _detOutNameAnsi = IntPtr.Zero; }
            if (_recInNameAnsi != IntPtr.Zero) { Marshal.FreeHGlobal(_recInNameAnsi); _recInNameAnsi = IntPtr.Zero; }
            if (_recOutNameAnsi != IntPtr.Zero) { Marshal.FreeHGlobal(_recOutNameAnsi); _recOutNameAnsi = IntPtr.Zero; }

            if (_detSession != IntPtr.Zero && _fnReleaseSession != null) { try { _fnReleaseSession(_detSession); } catch { } _detSession = IntPtr.Zero; }
            if (_recSession != IntPtr.Zero && _fnReleaseSession != null) { try { _fnReleaseSession(_recSession); } catch { } _recSession = IntPtr.Zero; }
            if (_memInfo != IntPtr.Zero && _fnReleaseMemInfo != null) { try { _fnReleaseMemInfo(_memInfo); } catch { } _memInfo = IntPtr.Zero; }
            if (_env != IntPtr.Zero && _fnReleaseEnv != null) { try { _fnReleaseEnv(_env); } catch { } _env = IntPtr.Zero; }
        }

        public void Dispose()
        {
            lock (_inferLock)
            {
                if (_disposed) return;
                _disposed = true;
                _available = false;
                ReleaseNativeResourcesLocked();
            }
        }
    }
}
