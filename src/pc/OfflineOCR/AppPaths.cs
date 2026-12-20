using System;
using System.IO;

namespace OfflineOcr
{
    /// <summary>应用路径约定：所有数据都留在本机，不访问网络。</summary>
    internal static class AppPaths
    {
        public static string BaseDir
        {
            get { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'); }
        }

        public static string ModelsDir
        {
            get
            {
                string p = Path.Combine(BaseDir, "models");
                if (Directory.Exists(p)) return p;
                // 开发期：从可执行目录向上查找仓库根的 models
                var dir = new DirectoryInfo(BaseDir);
                for (int i = 0; i < 8 && dir != null; i++)
                {
                    string cand = Path.Combine(dir.FullName, "models");
                    if (Directory.Exists(Path.Combine(cand, "ppocrv6-small"))) return cand;
                    dir = dir.Parent;
                }
                return p;
            }
        }

        public static string DataDir
        {
            get
            {
                string p = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "离线OCR");
                Directory.CreateDirectory(p);
                return p;
            }
        }

        public static string ExportDir
        {
            get
            {
                string p = Path.Combine(DataDir, "导出");
                Directory.CreateDirectory(p);
                return p;
            }
        }

        public static string ReceiveDir
        {
            get
            {
                string p = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "离线OCR接收");
                Directory.CreateDirectory(p);
                return p;
            }
        }

        public static string ChatDbPath
        {
            get { return Path.Combine(DataDir, "chat.json"); }
        }

        public static string SettingsPath
        {
            get { return Path.Combine(DataDir, "settings.json"); }
        }
    }
}
