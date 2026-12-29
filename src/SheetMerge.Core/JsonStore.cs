using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace SheetMerge.Core
{
    /// <summary>
    /// DataContract-JSON persistence used for settings, presets, the merge manifest and results.
    /// DataContractJsonSerializer is available identically on .NET Framework 4.8 and .NET 8/10,
    /// so no third-party JSON dependency is needed. All operations are failure-safe:
    /// load returns a fallback, save writes atomically (temp file + replace) and never throws.
    /// </summary>
    public static class JsonStore
    {
        public static string Serialize<T>(T value)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(T));
                ser.WriteObject(ms, value);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        public static T Deserialize<T>(string json)
        {
            using (MemoryStream ms = new MemoryStream(Encoding.UTF8.GetBytes(json ?? string.Empty)))
            {
                DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(T));
                return (T)ser.ReadObject(ms);
            }
        }

        public static T Load<T>(string path, Func<T> fallback)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    T value = Deserialize<T>(json);
                    if (value != null) return value;
                    Log.Warn("JsonStore: '" + path + "' deserialised to null; using defaults.");
                }
            }
            catch (Exception ex)
            {
                Log.Error("JsonStore: failed to load '" + path + "'; using defaults.", ex);
            }
            return fallback != null ? fallback() : default(T);
        }

        public static bool Save<T>(string path, T value)
        {
            string tempPath = null;
            try
            {
                if (string.IsNullOrEmpty(path)) return false;
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                string json = Serialize(value);
                tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tempPath, json, Encoding.UTF8);
                if (File.Exists(path))
                {
                    File.Replace(tempPath, path, null);
                }
                else
                {
                    File.Move(tempPath, path);
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("JsonStore: failed to save '" + path + "'.", ex);
                try { if (tempPath != null && File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                return false;
            }
        }
    }
}
