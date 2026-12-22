using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace GameOS.Core
{
    public static class JsonHelper
    {
        private static JavaScriptSerializer CreateSerializer()
        {
            var ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            ser.RecursionLimit = 100;
            return ser;
        }

        public static string Serialize(object obj)
        {
            return CreateSerializer().Serialize(obj);
        }

        public static T Deserialize<T>(string json)
        {
            return CreateSerializer().Deserialize<T>(json);
        }

        public static void WriteJsonAtomic(string filePath, object data)
        {
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempPath = filePath + ".tmp";
            string json = Serialize(data);
            File.WriteAllText(tempPath, json, Encoding.UTF8);

            if (File.Exists(filePath))
            {
                try
                {
                    File.Replace(tempPath, filePath, null);
                }
                catch
                {
                    File.Copy(tempPath, filePath, true);
                    File.Delete(tempPath);
                }
            }
            else
            {
                File.Move(tempPath, filePath);
            }
        }
    }

    public static class AppLogger
    {
        private static readonly object LockObj = new object();
        private static string _logPath;

        public static void Init(string logPath)
        {
            _logPath = logPath;
        }

        public static void Info(string message)
        {
            Write("INFO", message);
        }

        public static void Warn(string message)
        {
            Write("WARN", message);
        }

        public static void Error(string message, Exception ex = null)
        {
            string full = ex == null ? message : string.Format("{0} | {1}: {2}", message, ex.GetType().Name, ex.Message);
            Write("ERROR", full);
        }

        private static void Write(string level, string message)
        {
            if (string.IsNullOrEmpty(_logPath)) return;
            try
            {
                lock (LockObj)
                {
                    string dir = Path.GetDirectoryName(_logPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}{3}", DateTime.Now, level, message, Environment.NewLine);
                    File.AppendAllText(_logPath, line, Encoding.UTF8);
                }
            }
            catch { }
        }
    }
}
