using System;
using System.IO;
using System.Security.Cryptography;

namespace OfflineOcr.Core.Ocr
{
    /// <summary>
    /// 模型兼容层：部分新模型使用 ONNX IR v10 头部，而 Win7 可用的 ONNX Runtime 1.13 最高支持 IR v8。
    /// IR 版本只影响图特性声明，算子语义由 opset 决定；此处仅在内存/缓存副本里把 ir_version 降为 8，
    /// 不改动用户原始模型文件，也不改变任何权重。
    /// </summary>
    internal static class OnnxCompat
    {
        public const int MaxIrVersion = 8;

        public static string EnsureLoadable(string modelPath)
        {
            byte[] head = new byte[16];
            int n;
            using (var fs = new FileStream(modelPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                n = fs.Read(head, 0, head.Length);
            }
            if (n < 3 || head[0] != 0x08) return modelPath; // 不是 ModelProto 起始的 ir_version 字段

            int value = 0, shift = 0, pos = 1;
            while (pos < n)
            {
                byte b = head[pos++];
                value |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
            }
            if (value <= MaxIrVersion) return modelPath;
            if (value >= 128) return modelPath; // 多字节变长，交给上层报错

            string cacheDir = Path.Combine(AppPaths.DataDir, "modelcache");
            Directory.CreateDirectory(cacheDir);
            string hash;
            using (var md5 = MD5.Create())
            using (var fs = File.OpenRead(modelPath))
            {
                hash = BitConverter.ToString(md5.ComputeHash(fs)).Replace("-", "").Substring(0, 12);
            }
            string outPath = Path.Combine(cacheDir, Path.GetFileNameWithoutExtension(modelPath) + "_" + hash + "_ir8.onnx");
            if (File.Exists(outPath)) return outPath;

            byte[] all = File.ReadAllBytes(modelPath);
            all[1] = (byte)MaxIrVersion;
            string tmp = outPath + ".tmp";
            File.WriteAllBytes(tmp, all);
            if (File.Exists(outPath)) File.Delete(outPath);
            File.Move(tmp, outPath);
            return outPath;
        }
    }
}
