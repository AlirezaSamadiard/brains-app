using System.IO;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace BB.Windows.Services;

/// <summary>
/// How near each point of a photo is, from a small on-device depth model (Depth
/// Anything V2, Apache-2.0; Mac: DepthEstimator). Loaded only while a 3D model
/// is being built, then let go.
/// </summary>
public static class DepthEstimator
{
    private static readonly string modelPath = Path.Combine(AppContext.BaseDirectory, "depth", "depth-anything-v2-small-int8.onnx");

    /// <summary>(skin BGRA top-down, width, height) → nearness 0 (far) to 1 (near) at outputWidth × outputHeight.</summary>
    public static float[]? Nearness(byte[] bgra, int width, int height, int outputWidth, int outputHeight)
    {
        if (!File.Exists(modelPath)) { return null; }
        try
        {
            // The model wants sides that are multiples of 14; keep the picture's shape.
            var isWide = width >= height;
            int inputWidth = isWide ? 518 : 392, inputHeight = isWide ? 392 : 518;
            float[] mean = { 0.485f, 0.456f, 0.406f }, deviation = { 0.229f, 0.224f, 0.225f };
            var input = new DenseTensor<float>(new[] { 1, 3, inputHeight, inputWidth });
            for (var y = 0; y < inputHeight; y++)
            {
                for (var x = 0; x < inputWidth; x++)
                {
                    var i = (Math.Min(height - 1, y * height / inputHeight) * width + Math.Min(width - 1, x * width / inputWidth)) * 4;
                    input[0, 0, y, x] = (bgra[i + 2] / 255f - mean[0]) / deviation[0];
                    input[0, 1, y, x] = (bgra[i + 1] / 255f - mean[1]) / deviation[1];
                    input[0, 2, y, x] = (bgra[i] / 255f - mean[2]) / deviation[2];
                }
            }
            using var options = new SessionOptions { IntraOpNumThreads = 2 };
            using var session = new InferenceSession(modelPath, options);
            var inputName = session.InputMetadata.Keys.First();
            using var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor(inputName, input) });
            var depth = results.First().AsTensor<float>();
            var dimensions = depth.Dimensions.ToArray();
            int depthHeight = dimensions[^2], depthWidth = dimensions[^1];
            var values = new float[outputWidth * outputHeight];
            for (var y = 0; y < outputHeight; y++)
            {
                for (var x = 0; x < outputWidth; x++)
                {
                    var sourceY = Math.Min(depthHeight - 1, y * depthHeight / Math.Max(1, outputHeight - 1));
                    var sourceX = Math.Min(depthWidth - 1, x * depthWidth / Math.Max(1, outputWidth - 1));
                    values[y * outputWidth + x] = dimensions.Length == 4 ? depth[0, 0, sourceY, sourceX] : depth[0, sourceY, sourceX];
                }
            }
            float low = values.Min(), high = values.Max();
            return high > low ? values.Select(value => (value - low) / (high - low)).ToArray() : null;
        }
        catch (Exception exception) when (exception is OnnxRuntimeException or DllNotFoundException or EntryPointNotFoundException or IndexOutOfRangeException)
        {
            BB.Infra.Log.Error("Depth model failed", exception);
            return null;
        }
    }
}
