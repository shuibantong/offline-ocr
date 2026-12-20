using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace OfflineOcr.Core.Ocr
{
    /// <summary>ONNX 会话封装：模型全部来自本地文件，绝不联网。</summary>
    internal sealed class OrtSession : IDisposable
    {
        private readonly InferenceSession _session;
        public readonly string InputName;
        public readonly string OutputName;

        public OrtSession(string modelPath, int threads)
        {
            var opt = new SessionOptions();
            opt.IntraOpNumThreads = Math.Max(1, threads);
            opt.InterOpNumThreads = 1;
            opt.GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL;
            opt.EnableCpuMemArena = true;
            opt.EnableMemoryPattern = true;
            _session = new InferenceSession(OnnxCompat.EnsureLoadable(modelPath), opt);
            foreach (var kv in _session.InputMetadata)
            {
                InputName = kv.Key;
                break;
            }
            foreach (var kv in _session.OutputMetadata)
            {
                OutputName = kv.Key;
                break;
            }
        }

        public float[] Run(float[] data, int[] dims, out int[] outDims)
        {
            var tensor = new DenseTensor<float>(data, dims);
            using (var results = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(InputName, tensor) }))
            {
                var t = results.First().AsTensor<float>();
                var dense = t as DenseTensor<float>;
                float[] arr;
                int total = 1;
                outDims = new int[t.Rank];
                for (int i = 0; i < t.Rank; i++)
                {
                    outDims[i] = t.Dimensions[i];
                    total *= outDims[i];
                }
                if (dense != null)
                {
                    arr = dense.Buffer.ToArray();
                }
                else
                {
                    arr = new float[total];
                    for (int i = 0; i < total; i++) arr[i] = t.GetValue(i);
                }
                return arr;
            }
        }

        /// <summary>一次前向取得全部输出（版面模型有多组输出）。</summary>
        public List<OrtTensor> RunAll(float[] data, int[] dims)
        {
            var tensor = new DenseTensor<float>(data, dims);
            var list = new List<OrtTensor>();
            using (var results = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(InputName, tensor) }))
            {
                foreach (var r in results)
                {
                    var t = r.AsTensor<float>();
                    int total = 1;
                    var d = new int[t.Rank];
                    for (int i = 0; i < t.Rank; i++)
                    {
                        d[i] = t.Dimensions[i];
                        total *= d[i];
                    }
                    var dense = t as DenseTensor<float>;
                    float[] arr;
                    if (dense != null)
                    {
                        arr = dense.Buffer.ToArray();
                    }
                    else
                    {
                        arr = new float[total];
                        for (int i = 0; i < total; i++) arr[i] = t.GetValue(i);
                    }
                    list.Add(new OrtTensor { Name = r.Name, Dims = d, Data = arr });
                }
            }
            return list;
        }

        public void Dispose()
        {
            _session.Dispose();
        }
    }

    internal sealed class OrtTensor
    {
        public string Name;
        public int[] Dims;
        public float[] Data;
    }
}
