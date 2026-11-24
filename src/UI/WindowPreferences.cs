using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace MarginDesktop.UI {
  // Atomic persisted UI window dimensions & opacity preferences (WPF DIPs).
  public sealed class WindowPreferences : IDisposable {
    public sealed class State {
      public readonly double Width;
      public readonly double Height;
      public readonly double Opacity;

      public State(double width, double height, double opacity) {
        Width = width;
        Height = height;
        Opacity = opacity;
      }
    }

    readonly object Gate = new object();
    readonly Dictionary<string, State> States = new Dictionary<string, State>();
    readonly Timer SaveTimer;
    readonly string StateFile;
    bool Dirty;
    bool Disposed;
    public string LastError { get; private set; }

    public WindowPreferences(string stateFile) {
      if (!string.IsNullOrWhiteSpace(stateFile)) {
        try {
          StateFile = Path.GetFullPath(stateFile);
          Load();
        } catch (Exception error) {
          LastError = error.Message;
        }
      }
      SaveTimer = new Timer(delegate(object s) { Flush(); }, null, Timeout.Infinite, Timeout.Infinite);
    }

    public State Get(string surface) {
      lock (Gate) {
        State state;
        return surface != null && States.TryGetValue(surface, out state) ? state : null;
      }
    }

    public bool Update(string surface, double width, double height, double opacity) {
      if (!KnownSurface(surface) || !ValidSize(width) || !ValidSize(height) || !ValidOpacity(opacity)) return false;
      lock (Gate) {
        if (Disposed) return false;
        State previous;
        if (States.TryGetValue(surface, out previous) &&
            Math.Abs(previous.Width - width) < 0.5 &&
            Math.Abs(previous.Height - height) < 0.5 &&
            Math.Abs(previous.Opacity - opacity) < 0.5) {
          return true;
        }
        States[surface] = new State(width, height, opacity);
        Dirty = true;
        SaveTimer.Change(350, Timeout.Infinite);
        return true;
      }
    }

    public bool Flush() {
      lock (Gate) { return FlushLocked(); }
    }

    bool FlushLocked() {
      if (!Dirty || StateFile == null) return true;
      string temporary = null;
      try {
        string dir = Path.GetDirectoryName(StateFile);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var document = new Dictionary<string, object> { { "version", 1 } };
        foreach (var item in States) {
          document[item.Key] = new Dictionary<string, double> {
            { "width", item.Value.Width },
            { "height", item.Value.Height },
            { "opacity", item.Value.Opacity }
          };
        }
        string json = new JavaScriptSerializer().Serialize(document) + Environment.NewLine;
        temporary = StateFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
          using (var writer = new StreamWriter(stream, new UTF8Encoding(false))) {
            writer.Write(json);
            writer.Flush();
            stream.Flush(true);
          }
        }
        if (File.Exists(StateFile)) File.Replace(temporary, StateFile, null);
        else File.Move(temporary, StateFile);
        temporary = null;
        Dirty = false;
        LastError = null;
        return true;
      } catch (Exception error) {
        LastError = error.Message;
        return false;
      } finally {
        if (temporary != null) {
          try { File.Delete(temporary); } catch { }
        }
      }
    }

    void Load() {
      if (!File.Exists(StateFile)) return;
      var info = new FileInfo(StateFile);
      if (info.Length > 32768) return;
      var document = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(StateFile, Encoding.UTF8)) as Dictionary<string, object>;
      if (document == null) return;
      foreach (string surface in new string[] { "result", "quick", "settings" }) {
        object value;
        if (!document.TryGetValue(surface, out value)) continue;
        var record = value as Dictionary<string, object>;
        double width, height, opacity;
        if (record != null && Field(record, "width", out width) && Field(record, "height", out height) && Field(record, "opacity", out opacity) &&
            ValidSize(width) && ValidSize(height) && ValidOpacity(opacity)) {
          States[surface] = new State(width, height, opacity);
        }
      }
    }

    static bool KnownSurface(string value) { return value == "result" || value == "quick" || value == "settings"; }
    static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
    static bool ValidSize(double value) { return Finite(value) && value > 0 && value <= 16384; }
    static bool ValidOpacity(double value) { return Finite(value) && value >= 20 && value <= 100; }

    static bool Field(Dictionary<string, object> record, string key, out double value) {
      object raw;
      value = 0;
      return record.TryGetValue(key, out raw) && Number(raw, out value);
    }

    static bool Number(object raw, out double value) {
      value = 0;
      if (!(raw is int || raw is long || raw is decimal || raw is double || raw is float)) return false;
      value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
      return Finite(value);
    }

    public void Dispose() {
      lock (Gate) {
        if (Disposed) return;
        Disposed = true;
        SaveTimer.Dispose();
        FlushLocked();
      }
    }
  }
}
