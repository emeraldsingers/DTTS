using System.Runtime.InteropServices;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Serilog;

namespace DiffTTS.Core.Onnx;

/// <summary>A GPU the selected runner can use. <see cref="Index"/> is the device id handed to the execution provider.</summary>
public sealed record GpuDevice(int Index, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Lists GPUs by name so the settings can show them instead of a bare number.</summary>
public static class GpuDevices
{
    public static IReadOnlyList<GpuDevice> For(OnnxRunner runner) => runner switch
    {
        OnnxRunner.Cuda => Cuda(),
        OnnxRunner.DirectML => DirectMl(),
        _ => [],
    };

    /// <summary>The device to select: the saved one when it still exists, else the first listed.</summary>
    public static GpuDevice? Pick(IReadOnlyList<GpuDevice> devices, int saved) => devices.FirstOrDefault(d => d.Index == saved) ?? (devices.Count > 0 ? devices[0] : null);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CuInit(uint flags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CuDeviceGetCount(out int count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CuDeviceGetName(byte[] name, int length, int device);

    private static List<GpuDevice> Cuda()
    {
        string[] candidates = OperatingSystem.IsWindows() ? ["nvcuda.dll"] : ["libcuda.so.1", "libcuda.so"];
        foreach (var candidate in candidates)
        {
            if (!NativeLibrary.TryLoad(candidate, out var lib))
            {
                continue;
            }
            try
            {
                return ReadCudaNames(lib);
            }
            catch (Exception e) when (e is EntryPointNotFoundException or MarshalDirectiveException)
            {
                Log.Warning(e, "Could not list CUDA devices through {Library}", candidate);
            }
            finally
            {
                NativeLibrary.Free(lib);
            }
        }
        return [];
    }

    private static List<GpuDevice> ReadCudaNames(nint lib)
    {
        var init = Marshal.GetDelegateForFunctionPointer<CuInit>(NativeLibrary.GetExport(lib, "cuInit"));
        var count = Marshal.GetDelegateForFunctionPointer<CuDeviceGetCount>(NativeLibrary.GetExport(lib, "cuDeviceGetCount"));
        var getName = Marshal.GetDelegateForFunctionPointer<CuDeviceGetName>(NativeLibrary.GetExport(lib, "cuDeviceGetName"));
        var list = new List<GpuDevice>();
        if (init(0) != 0 || count(out var n) != 0)
        {
            return list;
        }
        for (var i = 0; i < n; i++)
        {
            var bytes = new byte[256];
            if (getName(bytes, bytes.Length, i) == 0)
            {
                list.Add(new GpuDevice(i, Encoding.UTF8.GetString(bytes).TrimEnd('\0')));
            }
        }
        return list;
    }

    private static IReadOnlyList<GpuDevice> DirectMl()
    {
#if ONNXRUNTIME_DML
        // The DirectML device id is the position among the "dml" devices of ONNX Runtime, as in OpenUtau (Onnx.cs).
        try
        {
            return [.. OrtEnv.Instance().GetEpDevices()
                .Where(d => d.EpName.Contains("dml", StringComparison.OrdinalIgnoreCase))
                .Select((d, i) => (Device: d, Index: i))
                .Where(x => x.Device.HardwareDevice.Type == OrtHardwareDeviceType.GPU)
                .Select(x => new GpuDevice(x.Index, DescribeDirectMl(x.Device)))];
        }
        catch (Exception e) when (e is OnnxRuntimeException or EntryPointNotFoundException or DllNotFoundException)
        {
            Log.Warning(e, "Could not list DirectML devices");
            return [];
        }
#else
        return [];
#endif
    }

#if ONNXRUNTIME_DML
    private static string DescribeDirectMl(OrtEpDevice device)
    {
        foreach (var item in device.HardwareDevice.Metadata.Entries)
        {
            if (item.Key.Equals("description", StringComparison.OrdinalIgnoreCase))
            {
                return item.Value;
            }
        }
        return $"{device.EpName} {device.HardwareDevice.Vendor}";
    }
#endif
}
