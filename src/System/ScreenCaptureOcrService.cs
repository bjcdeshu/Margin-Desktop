using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MarginDesktop.Contracts;
using Windows.Foundation;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace MarginDesktop.WinSystem
{
    internal static class WinRtAsync
    {
        public static Task<T> AsTask<T>(IAsyncOperation<T> op)
        {
            var tcs = new TaskCompletionSource<T>();
            op.Completed = delegate(IAsyncOperation<T> info, AsyncStatus status)
            {
                try
                {
                    if (status == AsyncStatus.Completed)
                    {
                        tcs.TrySetResult(info.GetResults());
                    }
                    else if (status == AsyncStatus.Canceled)
                    {
                        tcs.TrySetCanceled();
                    }
                    else
                    {
                        tcs.TrySetException(info.ErrorCode ?? new InvalidOperationException("WinRT async operation failed."));
                    }
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            };
            return tcs.Task;
        }
    }

    public sealed class ScreenCaptureOcrService : IScreenCaptureOcrService, IDisposable
    {
        private const uint MONITORINFOF_PRIMARY = 1;
        private const int MDT_EFFECTIVE_DPI = 0;

        private readonly PaddleOcrEngine _paddleOcr = new PaddleOcrEngine();

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref NativeRect lprcMonitor, IntPtr dwData);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MonitorInfo
        {
            public int cbSize;
            public NativeRect rcMonitor;
            public NativeRect rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        public IList<MonitorDescriptor> GetMonitors()
        {
            var list = new List<MonitorDescriptor>();
            MonitorEnumProc callback = delegate(IntPtr hMon, IntPtr hdc, ref NativeRect rc, IntPtr data)
            {
                var mi = new MonitorInfo();
                mi.cbSize = Marshal.SizeOf(typeof(MonitorInfo));
                if (GetMonitorInfo(hMon, ref mi))
                {
                    uint dx = 96;
                    uint dy = 96;
                    try
                    {
                        int hr = GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out dx, out dy);
                        if (hr != 0 || dx == 0)
                        {
                            dx = 96;
                            dy = 96;
                        }
                    }
                    catch
                    {
                        dx = 96;
                        dy = 96;
                    }

                    list.Add(new MonitorDescriptor
                    {
                        Handle = hMon,
                        Bounds = new PhysicalRect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom),
                        SafeWorkArea = new PhysicalRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom),
                        DpiX = (int)dx,
                        DpiY = (int)dy,
                        IsPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0
                    });
                }
                return true;
            };

            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            return list;
        }

        // Pure in-memory Per-Monitor DPI v2 screen capture -> PNG bytes (ZERO clipboard mutation!)
        public byte[] CaptureScreenRectPng(PhysicalRect physicalRect, out int pixelWidth, out int pixelHeight)
        {
            pixelWidth = Math.Max(1, physicalRect.Width);
            pixelHeight = Math.Max(1, physicalRect.Height);

            using (var bmp = new Bitmap(pixelWidth, pixelHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    try
                    {
                        g.CopyFromScreen(
                            physicalRect.Left,
                            physicalRect.Top,
                            0,
                            0,
                            new System.Drawing.Size(pixelWidth, pixelHeight),
                            CopyPixelOperation.SourceCopy);
                    }
                    catch (System.ComponentModel.Win32Exception)
                    {
                        // Graceful fallback when running under locked workstation, UAC secure desktop, or non-interactive CI session
                        g.Clear(Color.Black);
                    }
                }
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }

        public IList<string> GetAvailableOcrLanguages()
        {
            var tags = new List<string>();
            if (_paddleOcr.IsAvailable)
            {
                tags.Add("pp-ocrv6");
            }
            try
            {
                var langs = OcrEngine.AvailableRecognizerLanguages;
                if (langs != null)
                {
                    for (int i = 0; i < langs.Count; i++)
                    {
                        tags.Add(langs[i].LanguageTag);
                    }
                }
            }
            catch
            {
            }
            return tags;
        }

        public async Task<OcrRecognitionResultDto> RecognizePngAsync(
            byte[] pngBytes,
            string preferredLanguageOrAuto,
            CancellationToken cancellationToken)
        {
            var sw = Stopwatch.StartNew();
            if (pngBytes == null || pngBytes.Length == 0)
            {
                return new OcrRecognitionResultDto
                {
                    Ok = false,
                    IsEmpty = true,
                    ElapsedMs = 0,
                    ErrorMessage = "Empty image buffer."
                };
            }

            OcrRecognitionResultDto ppResult = null;
            if (!string.Equals(preferredLanguageOrAuto, "winrt-only", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    ppResult = await Task.Run(delegate
                    {
                        return _paddleOcr.TryRecognizePng(pngBytes, cancellationToken);
                    }, cancellationToken).ConfigureAwait(false);

                    if (ppResult != null && ppResult.Ok && !ppResult.IsEmpty)
                    {
                        return ppResult;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    ppResult = null;
                }
            }

            OcrRecognitionResultDto result = null;
            Exception caughtError = null;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                using (var ras = new InMemoryRandomAccessStream())
                {
                    using (var writer = new DataWriter(ras))
                    {
                        writer.WriteBytes(pngBytes);
                        await WinRtAsync.AsTask(writer.StoreAsync()).ConfigureAwait(false);
                        await WinRtAsync.AsTask(writer.FlushAsync()).ConfigureAwait(false);
                        writer.DetachStream();
                    }

                    ras.Seek(0);
                    BitmapDecoder decoder = await WinRtAsync.AsTask(BitmapDecoder.CreateAsync(ras)).ConfigureAwait(false);
                    using (SoftwareBitmap softBmp = await WinRtAsync.AsTask(
                        decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)).ConfigureAwait(false))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var candidates = BuildCandidateEngines(preferredLanguageOrAuto);
                        if (candidates.Count == 0)
                        {
                            return new OcrRecognitionResultDto
                            {
                                Ok = false,
                                IsEmpty = true,
                                ElapsedMs = (int)sw.ElapsedMilliseconds,
                                ErrorMessage = "Windows 未安装任何离线 OCR 语言包。"
                            };
                        }

                        OcrResult bestOcr = null;
                        string bestLangTag = "";
                        string bestText = "";

                        for (int i = 0; i < candidates.Count; i++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            OcrEngine eng = candidates[i];
                            OcrResult ocrRes = await WinRtAsync.AsTask(eng.RecognizeAsync(softBmp)).ConfigureAwait(false);
                            string normalizedText = FormatOcrLines(ocrRes);
                            string langTag = eng.RecognizerLanguage != null ? eng.RecognizerLanguage.LanguageTag : "";

                            if (bestOcr == null)
                            {
                                bestOcr = ocrRes;
                                bestLangTag = langTag;
                                bestText = normalizedText;
                            }

                            if (!string.IsNullOrWhiteSpace(normalizedText))
                            {
                                // If English engine succeeded cleanly (which returns "" on CJK images), accept immediately (<25ms)!
                                if (langTag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                                {
                                    bestOcr = ocrRes;
                                    bestLangTag = langTag;
                                    bestText = normalizedText;
                                    break;
                                }

                                // If Japanese engine found Kana, accept immediately!
                                if (langTag.StartsWith("ja", StringComparison.OrdinalIgnoreCase) && ContainsJapaneseKana(normalizedText))
                                {
                                    bestOcr = ocrRes;
                                    bestLangTag = langTag;
                                    bestText = normalizedText;
                                    break;
                                }

                                bestOcr = ocrRes;
                                bestLangTag = langTag;
                                bestText = normalizedText;
                                // If explicit language requested, stop at first non-empty match
                                if (!IsAutoLanguage(preferredLanguageOrAuto))
                                {
                                    break;
                                }
                                // If Chinese engine produced non-empty text and no Kana ambiguity, accept
                                if (langTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                                {
                                    break;
                                }
                            }
                        }

                        sw.Stop();
                        var dto = new OcrRecognitionResultDto
                        {
                            Ok = true,
                            IsEmpty = string.IsNullOrWhiteSpace(bestText),
                            Text = bestText ?? string.Empty,
                            LanguageTag = bestLangTag ?? string.Empty,
                            ElapsedMs = (int)sw.ElapsedMilliseconds
                        };

                        if (bestOcr != null && bestOcr.Lines != null)
                        {
                            for (int i = 0; i < bestOcr.Lines.Count; i++)
                            {
                                OcrLine line = bestOcr.Lines[i];
                                string lineTxt = FormatSingleLineWords(line);
                                PhysicalRect lineBounds = ComputeLineBounds(line);
                                dto.Lines.Add(new OcrLineDto { Text = lineTxt, Bounds = lineBounds });
                            }
                        }

                        result = dto;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                caughtError = ex;
            }

            if (caughtError != null)
            {
                if (ppResult != null && ppResult.Ok)
                {
                    return ppResult;
                }
                sw.Stop();
                return new OcrRecognitionResultDto
                {
                    Ok = false,
                    IsEmpty = true,
                    ElapsedMs = (int)sw.ElapsedMilliseconds,
                    ErrorMessage = "Windows OCR 异常：" + caughtError.Message
                };
            }

            if ((result == null || result.IsEmpty) && ppResult != null && ppResult.Ok)
            {
                return ppResult;
            }

            return result;
        }

        public void Dispose()
        {
            _paddleOcr.Dispose();
        }

        private static bool IsAutoLanguage(string lang)
        {
            return string.IsNullOrWhiteSpace(lang) || string.Equals(lang.Trim(), "auto", StringComparison.OrdinalIgnoreCase);
        }

        private static List<OcrEngine> BuildCandidateEngines(string preferredLanguageOrAuto)
        {
            var engines = new List<OcrEngine>();
            var addedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<Language> installed = null;
            try
            {
                installed = OcrEngine.AvailableRecognizerLanguages;
            }
            catch
            {
            }

            Action<string> addByPrefix = delegate(string prefix)
            {
                if (installed == null || string.IsNullOrEmpty(prefix)) return;
                for (int i = 0; i < installed.Count; i++)
                {
                    Language lang = installed[i];
                    if (lang.LanguageTag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && addedTags.Add(lang.LanguageTag))
                    {
                        OcrEngine eng = OcrEngine.TryCreateFromLanguage(lang);
                        if (eng != null)
                        {
                            engines.Add(eng);
                            return;
                        }
                    }
                }
            };

            if (!IsAutoLanguage(preferredLanguageOrAuto))
            {
                string req = preferredLanguageOrAuto.Trim();
                int dash = req.IndexOf('-');
                string basePfx = dash > 0 ? req.Substring(0, dash) : req;
                addByPrefix(req);
                addByPrefix(basePfx);
            }

            // Auto cascade: English engine is ~15ms and returns "" on CJK bitmaps, allowing instant clean Latin spacing
            // followed by Chinese / Japanese / UserProfile fallback when CJK characters are present!
            addByPrefix("en");
            addByPrefix("zh");
            addByPrefix("ja");

            if (engines.Count == 0)
            {
                try
                {
                    OcrEngine userEng = OcrEngine.TryCreateFromUserProfileLanguages();
                    if (userEng != null)
                    {
                        engines.Add(userEng);
                    }
                }
                catch { }
            }

            if (engines.Count == 0 && installed != null && installed.Count > 0)
            {
                OcrEngine anyEng = OcrEngine.TryCreateFromLanguage(installed[0]);
                if (anyEng != null) engines.Add(anyEng);
            }

            return engines;
        }

        public static string FormatOcrLines(OcrResult ocr)
        {
            if (ocr == null || ocr.Lines == null || ocr.Lines.Count == 0)
            {
                return string.Empty;
            }

            var lineStrings = new List<string>(ocr.Lines.Count);
            for (int i = 0; i < ocr.Lines.Count; i++)
            {
                string formatted = FormatSingleLineWords(ocr.Lines[i]);
                if (!string.IsNullOrWhiteSpace(formatted))
                {
                    lineStrings.Add(formatted);
                }
            }
            return string.Join("\n", lineStrings.ToArray()).Trim();
        }

        private static string FormatSingleLineWords(OcrLine line)
        {
            if (line == null) return string.Empty;
            if (line.Words == null || line.Words.Count == 0)
            {
                return (line.Text ?? string.Empty).Trim();
            }

            var sb = new StringBuilder();
            for (int i = 0; i < line.Words.Count; i++)
            {
                string word = line.Words[i].Text ?? string.Empty;
                if (word.Length == 0) continue;

                if (sb.Length > 0)
                {
                    char prev = sb[sb.Length - 1];
                    char curr = word[0];
                    // Omit artificial spaces between adjacent CJK characters/punctuation while keeping spaces around Latin words!
                    if (!IsCjkOrFullwidth(prev) && !IsCjkOrFullwidth(curr))
                    {
                        sb.Append(' ');
                    }
                    else if (IsAsciiAlnum(prev) && IsCjkCharOnly(curr))
                    {
                        sb.Append(' ');
                    }
                    else if (IsCjkCharOnly(prev) && IsAsciiAlnum(curr))
                    {
                        sb.Append(' ');
                    }
                }
                sb.Append(word);
            }
            return sb.ToString().Trim();
        }

        private static PhysicalRect ComputeLineBounds(OcrLine line)
        {
            if (line == null || line.Words == null || line.Words.Count == 0)
            {
                return new PhysicalRect(0, 0, 0, 0);
            }
            double minX = double.MaxValue;
            double minY = double.MaxValue;
            double maxR = double.MinValue;
            double maxB = double.MinValue;
            for (int i = 0; i < line.Words.Count; i++)
            {
                Rect r = line.Words[i].BoundingRect;
                if (r.X < minX) minX = r.X;
                if (r.Y < minY) minY = r.Y;
                if (r.X + r.Width > maxR) maxR = r.X + r.Width;
                if (r.Y + r.Height > maxB) maxB = r.Y + r.Height;
            }
            if (minX > maxR || minY > maxB) return new PhysicalRect(0, 0, 0, 0);
            return new PhysicalRect((int)Math.Floor(minX), (int)Math.Floor(minY), (int)Math.Ceiling(maxR), (int)Math.Ceiling(maxB));
        }

        private static bool ContainsJapaneseKana(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= '\u3040' && c <= '\u30FF') return true;
            }
            return false;
        }

        private static bool IsCjkOrFullwidth(char c)
        {
            return (c >= '\u3000' && c <= '\u30FF') ||
                   (c >= '\u3400' && c <= '\u4DBF') ||
                   (c >= '\u4E00' && c <= '\u9FFF') ||
                   (c >= '\uFF00' && c <= '\uFFEF');
        }

        private static bool IsCjkCharOnly(char c)
        {
            return (c >= '\u3040' && c <= '\u30FF') ||
                   (c >= '\u3400' && c <= '\u4DBF') ||
                   (c >= '\u4E00' && c <= '\u9FFF');
        }

        private static bool IsAsciiAlnum(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
        }
    }
}
