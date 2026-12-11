using DiffTTS.Core.Onnx;
using Xunit;

namespace DiffTTS.Tests;

public sealed class GpuDevicesTests
{
    private static readonly GpuDevice[] Two = [new(0, "Integrated"), new(1, "Discrete")];

    [Fact]
    public void PickKeepsSavedIndex() => Assert.Equal("Discrete", GpuDevices.Pick(Two, 1)?.Name);

    [Fact]
    public void PickFallsBackToFirstWhenSavedIndexIsGone() => Assert.Equal("Integrated", GpuDevices.Pick(Two, 7)?.Name);

    [Fact]
    public void PickIsNullWithoutDevices() => Assert.Null(GpuDevices.Pick([], 0));

    [Fact]
    public void CpuHasNoGpuList() => Assert.Empty(GpuDevices.For(OnnxRunner.Cpu));

    [Fact]
    public void CudaDoesNotThrowWithoutDriver() => Assert.All(GpuDevices.For(OnnxRunner.Cuda), d => Assert.False(string.IsNullOrWhiteSpace(d.Name)));
}
