using System;
using System.IO;
using System.Linq;
using VideoJaNai.Cli;
using VideoJaNai.Core;
using Xunit;

namespace VideoJaNai.Core.Tests
{
    // The CUDA backend runs on TensorRT engines (TensorRT, or TensorRT-RTX on Windows) and on libaji's
    // built-in CUDA kernels. Without TensorRT the kernels run alone on an RTX 30 series or newer GPU;
    // an RTX 20 / GTX 16 series GPU then needs TensorRT, and an older one can't run CUDA at all.
    public class CudaSupportTests
    {
        static readonly ulong Bus1 = Nvml.PciId(0, 1, 0), Bus2 = Nvml.PciId(0, 2, 0), Bus3 = Nvml.PciId(0, 3, 0);
        static readonly NvidiaGpu Gtx1080 = new("NVIDIA GeForce GTX 1080", 6, 1, Bus1);
        static readonly NvidiaGpu Rtx2080 = new("NVIDIA GeForce RTX 2080", 7, 5, Bus2);
        static readonly NvidiaGpu Rtx3080 = new("NVIDIA GeForce RTX 3080", 8, 6, Bus3);

        static readonly CudaSupport Full = new(true, true);
        static readonly CudaSupport NativeOnly = new(false, true);
        static readonly CudaSupport Nothing = new(false, false);
        static readonly CudaSupport NativeButRequired = new(false, true, TensorRtRequired: true);

        static EncoderProbe Probe(params string[] gpus) => EncoderProbe.Parse(string.Join("\n", gpus.Append("ENCODER name=hevc_nvenc yuv420p=1 yuv420p10=1")))!;
        static string Gpu(int index, string vendor, ulong id, string name, bool isDefault = false) =>
            $"GPU index={index} vendor={vendor} default={(isDefault ? 1 : 0)} integrated=0 id={id} name={name}";

        [Theory]
        // engines, native kernels, platform needs TensorRT, compute capability -> state
        [InlineData(true, true, false, 8, 6, CudaState.Full)]
        [InlineData(true, false, false, 7, 5, CudaState.Full)]
        [InlineData(true, true, false, 6, 1, CudaState.TooOld)]
        [InlineData(true, true, true, 8, 6, CudaState.Full)]
        [InlineData(false, true, false, 8, 6, CudaState.NativeOnly)]
        [InlineData(false, true, false, 8, 0, CudaState.NativeOnly)]
        [InlineData(false, true, false, 12, 0, CudaState.NativeOnly)]
        [InlineData(false, true, false, 7, 5, CudaState.NeedsTensorRt)]
        [InlineData(false, true, false, 7, 0, CudaState.TooOld)]
        [InlineData(false, true, false, 6, 1, CudaState.TooOld)]
        [InlineData(false, false, false, 8, 6, CudaState.NeedsTensorRt)]
        [InlineData(false, true, true, 8, 6, CudaState.NeedsTensorRt)]
        public void TheStateFollowsTheGpuAndWhatIsInstalled(bool engines, bool native, bool required, int major, int minor, CudaState state)
        {
            var cuda = new CudaSupport(engines, native, required);
            Assert.Equal(state, cuda.StateOf(new NvidiaGpu("g", major, minor)));
            Assert.Equal(state is CudaState.Full or CudaState.NativeOnly, cuda.Usable(new NvidiaGpu("g", major, minor)));
        }

        [Fact]
        public void TheMinimumGpuDependsOnWhatIsInstalled()
        {
            Assert.Equal((7, 5), Full.MinComputeCapability);
            Assert.Equal((7, 5), new CudaSupport(true, false).MinComputeCapability);
            Assert.Equal((8, 0), NativeOnly.MinComputeCapability);
            Assert.Null(Nothing.MinComputeCapability);
            Assert.Null(NativeButRequired.MinComputeCapability);
            Assert.True(NativeOnly.NativeOnly);
            Assert.False(Full.NativeOnly);
            Assert.False(NativeButRequired.NativeOnly);
        }

        [Fact]
        public void ThePcsStateIsItsBestGpus()
        {
            // a GPU whose compute capability isn't known counts as one TensorRT runs on
            Assert.Equal(CudaState.Full, Full.StateOf(null));
            Assert.Equal(CudaState.NeedsTensorRt, NativeOnly.StateOf(null));

            // no NVIDIA GPU detected: CUDA is there with TensorRT (NVML may just be missing)
            Assert.Equal(CudaState.Full, Full.State([]));
            Assert.Equal(CudaState.NoNvidia, NativeOnly.State([]));
            Assert.Equal(CudaState.NoNvidia, Nothing.State([]));

            Assert.Equal(CudaState.NativeOnly, NativeOnly.State([Gtx1080, Rtx2080, Rtx3080]));
            Assert.Equal(CudaState.NeedsTensorRt, NativeOnly.State([Gtx1080, Rtx2080]));
            Assert.Equal(CudaState.TooOld, NativeOnly.State([Gtx1080]));
            Assert.Equal(CudaState.Full, Full.State([Gtx1080, Rtx2080]));
            Assert.True(CudaSupport.IsUsable(CudaState.Full));
            Assert.True(CudaSupport.IsUsable(CudaState.NativeOnly));
            Assert.False(CudaSupport.IsUsable(CudaState.NeedsTensorRt));
            Assert.False(CudaSupport.IsUsable(CudaState.TooOld));
            Assert.False(CudaSupport.IsUsable(CudaState.NoNvidia));
        }

        [Fact]
        public void TheProblemSaysWhatCudaNeeds()
        {
            Assert.Null(NativeOnly.ProblemText([Rtx3080]));
            Assert.Null(NativeOnly.ProblemText([Rtx2080, Rtx3080]));
            Assert.Null(Full.ProblemText([Rtx2080]));
            Assert.Null(NativeOnly.ProblemText([]));
            Assert.Equal("NVIDIA GeForce RTX 2080 needs the TensorRT component for CUDA: the built-in CUDA kernels need an RTX 30 series or newer GPU.",
                         NativeOnly.ProblemText([Gtx1080, Rtx2080]));
            Assert.Equal("CUDA needs the TensorRT component here.", Nothing.ProblemText([Rtx3080]));
            Assert.Equal("On Linux, CUDA needs the TensorRT component for now.", NativeButRequired.ProblemText([Rtx3080]));
            Assert.Equal("CUDA needs an NVIDIA GeForce RTX 20 / GTX 16 series or newer GPU (compute capability 7.5+); " +
                         "NVIDIA GeForce GTX 1080 is compute 6.1.", NativeOnly.ProblemText([Gtx1080]));
            Assert.Equal(NativeOnly.ProblemText([Rtx2080]), NativeOnly.ProblemText(Rtx2080));
            Assert.Null(NativeOnly.ProblemText(Rtx3080));
        }

        [Fact]
        public void WhatIsInstalledMakesTheSupport()
        {
            // on Linux CUDA needs TensorRT until libaji's aji_encode links cudart statically
            Assert.Equal(!OperatingSystem.IsWindows(), Platform.CudaNeedsTensorRt);
            Assert.Equal(Platform.CudaNeedsTensorRt, RuntimePacks.Cuda(Backend.Cuda, false, false, true).TensorRtRequired);
            Assert.True(RuntimePacks.Cuda(Backend.Cuda, true, false, false).EnginesInstalled);
            Assert.Equal(!Platform.CudaNeedsTensorRt, RuntimePacks.Cuda(Backend.Cuda, false, false, true).NativeOnly);
            // the engines are the fallback's: backend=CUDA runs TensorRT only, so TensorRT-RTX
            // installed without TensorRT leaves it on the built-in kernels
            Assert.False(RuntimePacks.Cuda(Backend.Cuda, false, true, true).EnginesInstalled);
            Assert.Equal(!Platform.CudaNeedsTensorRt, RuntimePacks.Cuda(Backend.Cuda, false, true, true).NativeOnly);
            Assert.Equal(OperatingSystem.IsWindows(), RuntimePacks.Cuda(Backend.TensorRtRtx, false, true, true).EnginesInstalled);
            Assert.False(RuntimePacks.Cuda(Backend.TensorRtRtx, true, false, true).EnginesInstalled);
            // either fallback, for choosing one: TensorRT-RTX counts on Windows only
            Assert.True(RuntimePacks.CudaAnyFallback(true, false, false).EnginesInstalled);
            Assert.Equal(OperatingSystem.IsWindows(), RuntimePacks.CudaAnyFallback(false, true, false).EnginesInstalled);

            using var t = new TempDir();
            Assert.False(RuntimePacks.CudaNativeInstalled(t.Path));
            t.File(OperatingSystem.IsWindows() ? "aji_cuda.dll" : "libaji_cuda.so");
            Assert.True(RuntimePacks.CudaNativeInstalled(t.Path));
        }

        [Fact]
        public void OnTheBuiltInKernelsAloneOnlyAnRtx30OrNewerUpscales()
        {
            var probe = Probe(Gpu(0, "nvidia", Bus2, Rtx2080.Name, isDefault: true), Gpu(1, "nvidia", Bus3, Rtx3080.Name),
                              Gpu(2, "amd", Bus1, "AMD Radeon RX 7800 XT"))
                .WithNvidia([Rtx2080, Rtx3080]);
            Assert.Equal([Rtx3080.Name], GpuChoice.BackendGpus(probe, false, NativeOnly).Select(g => g.Name));
            Assert.Equal([Rtx2080.Name, Rtx3080.Name], GpuChoice.BackendGpus(probe, false, Full).Select(g => g.Name));
            Assert.Equal([Rtx2080.Name, Rtx3080.Name], GpuChoice.BackendGpus(probe, false).Select(g => g.Name));
            Assert.Empty(GpuChoice.BackendGpus(probe, false, Nothing));
            Assert.Equal(3, GpuChoice.BackendGpus(probe, true, NativeOnly).Count);
            // Auto names the RTX 3080, since CUDA might otherwise pick the RTX 2080
            Assert.Equal(Bus3.ToString(), GpuChoice.Device(probe, false, null, NativeOnly));
            Assert.Null(GpuChoice.Device(probe, false, null, Full));
            // the RTX 2080 chosen in App Settings: Auto without TensorRT
            var rtx2080 = probe.Gpus[0];
            Assert.Null(GpuChoice.Chosen(probe, false, rtx2080.Id, rtx2080.Name, 0, NativeOnly));
            Assert.Equal(rtx2080, GpuChoice.Chosen(probe, false, rtx2080.Id, rtx2080.Name, 0, Full));
        }

        [Fact]
        public void TheEngineFallbackIsTensorRtRtxWhereItFits()
        {
            var rtx = Platform.TensorRtRtxAvailable ? Backend.TensorRtRtx : Backend.Cuda;
            // Auto: TensorRT-RTX when installed and the GPU's default, or when TensorRT isn't installed
            Assert.Equal(rtx, BackendNames.Resolve(false, null, true, true, true));
            Assert.Equal(Backend.Cuda, BackendNames.Resolve(false, null, true, true, false));
            Assert.Equal(rtx, BackendNames.Resolve(false, null, true, false, false));
            Assert.Equal(Backend.Cuda, BackendNames.Resolve(false, null, false, true, true));
            Assert.Equal(Backend.Cuda, BackendNames.Resolve(false, null, false, false, true));
            // chosen
            Assert.Equal(Backend.Cuda, BackendNames.Resolve(false, false, true, false, true));
            Assert.Equal(rtx, BackendNames.Resolve(false, true, false, true, false));
            // DirectML first (Windows)
            Assert.Equal(Platform.DirectMlAvailable ? Backend.DirectMl : rtx, BackendNames.Resolve(true, true, true));
        }

        [Fact]
        public void TheBackendIsCalledCuda()
        {
            Assert.Equal("CUDA", BackendNames.Conf(Backend.Cuda));
            Assert.Equal("cuda", BackendNames.Arg(Backend.Cuda));
            Assert.Equal("CUDA", BackendNames.Label(Backend.Cuda));
            Assert.Equal("TensorRT-RTX", BackendNames.Conf(Backend.TensorRtRtx));
            Assert.Equal("tensorrt-rtx", BackendNames.Arg(Backend.TensorRtRtx));
            Assert.Contains("backend=CUDA", AjiConf.Build(new EncodeJob()));
        }

        [Fact]
        public void TrtexecIsPassedOnlyWhenItIsThere()
        {
            using var t = new TempDir();
            var paths = AjiPaths.ForAnimeJaNaiFolder(Path.Join(t.Path, "animejanai"), Path.Join(t.Path, "c.conf"));
            var args = AjiArgs.Build(new EncodeJob(), paths, "a.mkv", "b.mkv", AjiMode.Encode);
            Assert.DoesNotContain("--trtexec", args);
            Assert.Contains("--backend cuda ", args);
            t.File(Path.Join("animejanai", "inference", Platform.Exe("trtexec")));
            Assert.Contains($"--trtexec \"{paths.TrtexecPath}\" --backend cuda ", AjiArgs.Build(new EncodeJob(), paths, "a.mkv", "b.mkv", AjiMode.Encode));
        }

        [Fact]
        public void TheDeclinedMarkIsReadFromComponentsJson()
        {
            using var t = new TempDir();
            Assert.False(RuntimePacks.TensorRtDeclined(t.Path));
            t.File("components.json", """{"installed":{"trt-rtx":"1"}}""");
            Assert.False(RuntimePacks.TensorRtDeclined(t.Path));
            t.File("components.json", """{"installed":{},"declined":["tensorrt"]}""");
            Assert.True(RuntimePacks.TensorRtDeclined(t.Path));
            t.File("components.json", """{"declined":["TensorRT"]}""");
            Assert.True(RuntimePacks.TensorRtDeclined(t.Path));
            t.File("components.json", """{"declined":[]}""");
            Assert.False(RuntimePacks.TensorRtDeclined(t.Path));
            t.File("components.json", "not json");
            Assert.False(RuntimePacks.TensorRtDeclined(t.Path));
        }

        [Theory]
        [InlineData("cuda", "cuda")]
        [InlineData("CUDA", "cuda")]
        [InlineData("cuda-native", "cuda")]
        [InlineData("tensorrt", "tensorrt")]
        [InlineData("TensorRT-RTX", "tensorrt-rtx")]
        [InlineData("directml", "directml")]
        [InlineData("auto", "auto")]
        public void BackendNamesOldAndNewAreAccepted(string given, string backend)
        {
            Assert.Equal(backend, Options.ParseBackend(given));
            Assert.Equal(backend, Flags.Parse(["--backend", given, "a.mkv"]).Options.Backend);
            Assert.Equal(backend, Config.Parse($"[gpu]\nbackend = {given}").Backend);
        }

        [Fact]
        public void SetupTakesTensorRtOrNoTensorRt()
        {
            Assert.True(Flags.Parse(["setup", "--tensorrt"]).TensorRt);
            Assert.True(Flags.Parse(["setup", "--no-tensorrt"]).NoTensorRt);
            var plain = Flags.Parse(["setup"]);
            Assert.False(plain.TensorRt || plain.NoTensorRt);
            Assert.Equal("give only one of --tensorrt and --no-tensorrt",
                         Assert.Throws<UsageException>(() => Flags.Parse(["setup", "--tensorrt", "--no-tensorrt"])).Message);
            Assert.Null(Options.ParseBackend("tensor"));
        }

        // The command line without TensorRT: CUDA on the built-in kernels where they run (Windows for
        // now), else it says to install TensorRT.
        [Fact]
        public void TheCommandLineRunsCudaWithoutTensorRtWhereItCan()
        {
            using var t = new TempDir();
            t.File(Path.Join("animejanai", "inference", Platform.Exe("aji_encode")));
            t.File(Path.Join("animejanai", "inference", OperatingSystem.IsWindows() ? "aji_cuda.dll" : "libaji_cuda.so"));
            var install = Install.Find(t.Path);
            Assert.False(install.TensorRtInstalled);
            Assert.True(install.CudaNativeAvailable);

            var rtx30 = Probe(Gpu(0, "nvidia", Bus3, Rtx3080.Name, isDefault: true)).WithNvidia([Rtx3080]);
            var rtx20 = Probe(Gpu(0, "nvidia", Bus2, Rtx2080.Name, isDefault: true)).WithNvidia([Rtx2080]);
            var both = Probe(Gpu(0, "nvidia", Bus2, Rtx2080.Name, isDefault: true), Gpu(1, "nvidia", Bus3, Rtx3080.Name))
                .WithNvidia([Rtx2080, Rtx3080]);
            if (!Platform.CudaNeedsTensorRt)
            {
                Assert.True(install.CudaFor(Backend.Cuda).NativeOnly);
                Assert.Equal(Backend.Cuda, Resolve.PickBackend(null, null, install, rtx30, [Rtx3080]));
                Assert.Equal(Backend.Cuda, Resolve.PickBackend("tensorrt", null, install, rtx30, [Rtx3080]));
                Assert.True(Resolve.NativeOnly(Backend.Cuda, install));
                Assert.False(Resolve.NativeOnly(Backend.DirectMl, install));
                // the RTX 2080 needs TensorRT: Auto takes DirectML, CUDA stops with why
                Assert.Equal(Backend.DirectMl, Resolve.PickBackend(null, null, install, rtx20, [Rtx2080]));
                var e = Assert.Throws<RunException>(() => Resolve.PickBackend("cuda", null, install, rtx20, [Rtx2080]));
                Assert.StartsWith("NVIDIA GeForce RTX 2080 needs the TensorRT component for CUDA", e.Message);
                Assert.Contains("videojanai setup --tensorrt", e.Message);
                // next to an RTX 3080, --device naming it says so
                var gpu = Assert.Throws<RunException>(() => Resolve.PickGpu("0", null, both, Backend.Cuda, install.CudaFor(Backend.Cuda)));
                Assert.StartsWith("NVIDIA GeForce RTX 2080 needs the TensorRT component", gpu.Message);
                Assert.Equal(Rtx3080.Name, Resolve.PickGpu("1", null, both, Backend.Cuda, install.CudaFor(Backend.Cuda))!.Name);
            }
            else
            {
                Assert.False(install.CudaFor(Backend.Cuda).NativeOnly);
                Assert.False(Resolve.NativeOnly(Backend.Cuda, install));
                var e = Assert.Throws<RunException>(() => Resolve.PickBackend("cuda", null, install, rtx30, [Rtx3080]));
                Assert.Equal("On Linux, CUDA needs the TensorRT component for now. Run `videojanai setup --tensorrt`.", e.Message);
            }

            // with TensorRT-RTX only (Windows): Auto takes it; the TensorRT fallback chosen (an older
            // saved TensorRT) runs backend=CUDA, which can't use TensorRT-RTX: the built-in kernels alone
            if (OperatingSystem.IsWindows())
            {
                t.File(Path.Join("animejanai", "inference", "aji_trtrtx.dll"));
                t.File(Path.Join("animejanai", "inference", "tensorrt_rtx_1_7.dll"));
                Assert.True(install.TensorRtRtxInstalled);
                Assert.Equal(Backend.TensorRtRtx, Resolve.PickBackend(null, null, install, rtx20, [Rtx2080]));
                Assert.Equal(Backend.TensorRtRtx, Resolve.PickBackend("cuda", null, install, rtx20, [Rtx2080]));
                Assert.False(Resolve.NativeOnly(Backend.TensorRtRtx, install));
                Assert.Equal(Rtx2080.Name, Resolve.PickGpu("0", null, both, Backend.TensorRtRtx, install.CudaFor(Backend.TensorRtRtx))!.Name);

                Assert.Equal(Backend.Cuda, Resolve.PickBackend("tensorrt", null, install, rtx30, [Rtx3080]));
                Assert.True(Resolve.NativeOnly(Backend.Cuda, install));
                Assert.StartsWith("NVIDIA GeForce RTX 2080 needs the TensorRT component",
                                  Assert.Throws<RunException>(() => Resolve.PickBackend("tensorrt", null, install, rtx20, [Rtx2080])).Message);
                Assert.Throws<RunException>(() => Resolve.PickGpu("0", null, both, Backend.Cuda, install.CudaFor(Backend.Cuda)));
            }

            // with TensorRT, the RTX 2080 runs CUDA too
            t.File(Path.Join("animejanai", "inference", Platform.Exe("trtexec")));
            Assert.False(Resolve.NativeOnly(Backend.Cuda, install));
            Assert.Equal(Backend.Cuda, Resolve.PickBackend("tensorrt", null, install, rtx20, [Rtx2080]));
            // (Auto keeps TensorRT-RTX on Windows, installed and the RTX 2080's default)
            Assert.Equal(OperatingSystem.IsWindows() ? Backend.TensorRtRtx : Backend.Cuda, Resolve.PickBackend(null, null, install, rtx20, [Rtx2080]));
            Assert.Equal(Rtx2080.Name, Resolve.PickGpu("0", null, both, Backend.Cuda, install.CudaFor(Backend.Cuda))!.Name);
        }
    }
}
