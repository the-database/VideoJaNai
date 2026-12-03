using AnimeJaNaiConverterGui.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Splat;
using System;
using System.IO;
using System.Runtime.Serialization;
using VideoJaNai.ViewModels;
using Xunit;

namespace VideoJaNai.Tests
{
    // The backend is persisted as UseDirectMl (null in states that predate the app-wide setting, which
    // MigrateBackend fills from the selected workflow) plus UseTensorRtRtx, CUDA's engine fallback
    // (absent before it existed and while it's Auto: then TensorRT-RTX when its component is
    // installed, else TensorRT). A state saved with the TensorRT or TensorRT-RTX backend loads as CUDA
    // with that fallback.
    public class BackendStateTests
    {
        static BackendStateTests()
        {
            // The suspension driver builds the view model without arguments; it resolves its
            // services through Splat, as in the app.
            Locator.CurrentMutable.RegisterConstant<IPythonService>(new FakePythonService());
            Locator.CurrentMutable.RegisterConstant<IUpdateManagerService>(new FakeUpdateManagerService());
        }

        static string State(string? useDirectMl, bool workflowDirectMl, string extra = "") => $$"""
            {
              "$type": "VideoJaNai.ViewModels.MainWindowViewModel, VideoJaNai",
              {{(useDirectMl is null ? "" : $"\"UseDirectMl\": {useDirectMl},")}}
              {{extra}}
              "Workflows": {
                "$type": "Avalonia.Collections.AvaloniaList`1[[VideoJaNai.ViewModels.UpscaleWorkflow, VideoJaNai]], Avalonia.Base",
                "$values": [
                  {
                    "$type": "VideoJaNai.ViewModels.UpscaleWorkflow, VideoJaNai",
                    "WorkflowName": "Workflow 1",
                    "WorkflowIndex": 0,
                    "TensorRtSelected": {{(workflowDirectMl ? "false" : "true")}},
                    "DirectMlSelected": {{(workflowDirectMl ? "true" : "false")}}
                  }
                ]
              },
              "SelectedWorkflowIndex": 0
            }
            """;

        static string Rtx(string value) => $"\"UseTensorRtRtx\": {value},";

        // What App does with a loaded state.
        static MainWindowViewModel Load(string json)
        {
            var vm = (MainWindowViewModel)JsonConvert.DeserializeObject<object>(json, NewtonsoftJsonSuspensionDriver.Settings)!;
            foreach (var wf in vm.Workflows)
            {
                wf.Vm = vm;
            }
            vm.MigrateBackend();
            return vm;
        }

        // ... with the trt-rtx component installed or not
        static MainWindowViewModel Load(string json, bool rtxInstalled)
        {
            using var _ = rtxInstalled ? null : FakePythonService.WithoutTensorRtRtx();
            return Load(json);
        }

        static string Save(MainWindowViewModel vm) => JsonConvert.SerializeObject(vm, NewtonsoftJsonSuspensionDriver.Settings);

        // CUDA with the TensorRT engine fallback, CUDA with TensorRT-RTX, DirectML
        public enum Backend { Cuda, CudaRtx, DirectMl }

        static Backend Selected(MainWindowViewModel vm)
        {
            var wf = vm.CurrentWorkflow!;
            var selected = vm.DirectMlBackendSelected ? Backend.DirectMl
                         : vm.TensorRtRtxBackendSelected ? Backend.CudaRtx
                         : Backend.Cuda;
            // the workflow (conf, aji_encode args, validation) agrees with the App Setting
            Assert.Equal(selected == Backend.DirectMl, wf.DirectMlSelected);
            Assert.Equal(selected != Backend.DirectMl, wf.CudaSelected);
            Assert.Equal(selected != Backend.DirectMl, wf.TensorRtSelected);
            Assert.Equal(selected == Backend.CudaRtx, wf.TensorRtRtxSelected);
            Assert.Equal(selected != Backend.DirectMl, vm.CudaBackendSelected);
            return selected;
        }

        // ... with the trt-rtx component installed or not
        static Backend Selected(MainWindowViewModel vm, bool rtxInstalled)
        {
            using var _ = rtxInstalled ? null : FakePythonService.WithoutTensorRtRtx();
            return Selected(vm);
        }

        // DirectML and TensorRT-RTX are Windows-only; elsewhere those settings run on CUDA with TensorRT.
        static Backend OnThisOs(Backend b) => OperatingSystem.IsWindows() ? b : Backend.Cuda;

        // States saved by released versions have no UseTensorRtRtx: they load exactly as before, except
        // that the engines are TensorRT-RTX's when its component is installed.
        [Theory]
        [InlineData("false", false, false, Backend.Cuda)]
        [InlineData("false", false, true, Backend.CudaRtx)]
        [InlineData("false", true, false, Backend.Cuda)]     // the app-wide setting wins over the legacy one
        [InlineData("false", true, true, Backend.CudaRtx)]
        [InlineData("true", false, false, Backend.DirectMl)]
        [InlineData("true", false, true, Backend.DirectMl)]
        [InlineData(null, false, false, Backend.Cuda)]       // per-workflow era: taken from the workflow
        [InlineData(null, false, true, Backend.CudaRtx)]
        [InlineData(null, true, false, Backend.DirectMl)]
        [InlineData(null, true, true, Backend.DirectMl)]
        public void OldStatesKeepTheirBackend(string? useDirectMl, bool workflowDirectMl, bool rtxInstalled, Backend expected)
        {
            var vm = Load(State(useDirectMl, workflowDirectMl), rtxInstalled);

            Assert.Null(vm.UseTensorRtRtx);
            Assert.True(vm.FallbackAutoSelected);
            Assert.Equal(useDirectMl is null ? workflowDirectMl : useDirectMl == "true", vm.UseDirectMl);
            Assert.Equal(OnThisOs(expected), Selected(vm, rtxInstalled));
        }

        // The TensorRT backend saved (UseTensorRtRtx false) is CUDA with the TensorRT fallback, the
        // TensorRT-RTX backend (true) CUDA with TensorRT-RTX, whether or not the component is installed
        // (TensorRT-RTX without it reports the missing components, as before).
        [Theory]
        [InlineData("false", false, Backend.Cuda)]
        [InlineData("false", true, Backend.Cuda)]
        [InlineData("true", false, Backend.CudaRtx)]
        [InlineData("true", true, Backend.CudaRtx)]
        public void SavedTensorRtBackendsAreCudaWithThatFallback(string useTensorRtRtx, bool rtxInstalled, Backend expected)
        {
            var vm = Load(State("false", false, Rtx(useTensorRtRtx)), rtxInstalled);

            Assert.Equal(useTensorRtRtx == "true", vm.UseTensorRtRtx);
            Assert.Equal(useTensorRtRtx == "false", vm.FallbackTensorRtSelected);
            Assert.Equal(useTensorRtRtx == "true", vm.FallbackTensorRtRtxSelected);
            Assert.False(vm.FallbackAutoSelected);
            Assert.Equal(OnThisOs(expected), Selected(vm, rtxInstalled));
            Assert.Equal(OperatingSystem.IsWindows(), vm.ShowEngineFallback);
        }

        [Theory]
        [InlineData("")]
        [InlineData("\"UseTensorRtRtx\": true,")]
        [InlineData("\"UseTensorRtRtx\": false,")]
        [InlineData("\"UseTensorRtRtx\": null,")]
        public void DirectMlIsUntouched(string extra)
        {
            foreach (var rtxInstalled in new[] { false, true })
            {
                var vm = Load(State("true", false, extra), rtxInstalled);
                Assert.Equal(OnThisOs(Backend.DirectMl), Selected(vm, rtxInstalled));
                Assert.False(vm.ShowEngineFallback);
            }
        }

        // Auto follows the component as it is installed or removed while the app runs.
        [Fact]
        public void AutoFollowsTheComponent()
        {
            var vm = Load(State("false", false));
            Assert.Equal(Backend.Cuda, Selected(vm, rtxInstalled: false));
            Assert.Equal(OnThisOs(Backend.CudaRtx), Selected(vm, rtxInstalled: true));
        }

        [Fact]
        public void AutoRoundTripsWithoutTheField()
        {
            var json = Save(Load(State("false", false)));

            Assert.Null(JObject.Parse(json).Property("UseTensorRtRtx"));
            var loaded = Load(json);
            Assert.Null(loaded.UseTensorRtRtx);
            Assert.Equal(OnThisOs(Backend.CudaRtx), Selected(loaded, rtxInstalled: true));
            Assert.Equal(Backend.Cuda, Selected(loaded, rtxInstalled: false));
        }

        // Picking an engine fallback in App Settings makes the choice explicit, saved as a bool; Auto
        // and DirectML save none.
        [Theory]
        [InlineData(Backend.Cuda, false)]
        [InlineData(Backend.CudaRtx, true)]
        [InlineData(Backend.DirectMl, null)]
        public void PickingABackendRoundTrips(Backend pick, bool? savedRtx)
        {
            var vm = Load(State("false", false));
            Action set = pick switch
            {
                Backend.Cuda => vm.SetFallbackTensorRt,
                Backend.CudaRtx => vm.SetFallbackTensorRtRtx,
                _ => vm.SetBackendDirectMl,
            };
            set();
            Assert.Equal(savedRtx, vm.UseTensorRtRtx);

            var json = Save(vm);
            Assert.Equal(savedRtx is null ? null : JTokenType.Boolean, JObject.Parse(json)["UseTensorRtRtx"]?.Type);
            foreach (var rtxInstalled in new[] { false, true })
            {
                var loaded = Load(json, rtxInstalled);
                Assert.Equal(savedRtx, loaded.UseTensorRtRtx);
                Assert.Equal(pick == Backend.DirectMl, loaded.UseDirectMl);
                Assert.Equal(OnThisOs(pick), Selected(loaded, rtxInstalled));
            }
        }

        // The backend fields as an older VideoJaNai declares them: UseTensorRtRtx as a plain bool (the
        // first version that had it), which Newtonsoft can't set from null.
        [DataContract]
        public class OlderVersionState
        {
            [DataMember]
            public bool? UseDirectMl { get; set; }

            [DataMember]
            public bool UseTensorRtRtx { get; set; }
        }

        static OlderVersionState LoadAsOlderVersion(string json) =>
            JsonConvert.DeserializeObject<OlderVersionState>(json,
                new JsonSerializerSettings { MetadataPropertyHandling = MetadataPropertyHandling.Ignore })!;

        [Fact]
        public void OlderVersionsLoadTheNewState()
        {
            // why null is never written: it would break that older version's load
            Assert.Throws<JsonSerializationException>(() => LoadAsOlderVersion("{\"UseTensorRtRtx\": null}"));

            var auto = LoadAsOlderVersion(Save(Load(State("false", false))));
            Assert.False(auto.UseTensorRtRtx);
            Assert.False(auto.UseDirectMl);

            var vm = Load(State("false", false));
            vm.SetFallbackTensorRtRtx();
            var rtx = LoadAsOlderVersion(Save(vm));
            Assert.True(rtx.UseTensorRtRtx);
            // a version without UseTensorRtRtx ignores it and reads this as TensorRT
            Assert.False(rtx.UseDirectMl);
        }

        // The backend row and the engine fallback row are separate: DirectML and back keeps the fallback.
        [Fact]
        public void SwitchingToDirectMlKeepsTheEngineFallback()
        {
            var vm = Load(State("false", false, Rtx("true")));
            Assert.Equal(OnThisOs(Backend.CudaRtx), Selected(vm));

            vm.SetBackendDirectMl();
            Assert.True(vm.UseTensorRtRtx);
            Assert.Equal(OnThisOs(Backend.DirectMl), Selected(vm));

            vm.SetBackendCuda();
            Assert.Equal(OnThisOs(Backend.CudaRtx), Selected(vm));

            vm.SetFallbackTensorRt();
            Assert.False(vm.UseTensorRtRtx);
            Assert.Equal(Backend.Cuda, Selected(vm));

            vm.SetFallbackAuto();
            Assert.Null(vm.UseTensorRtRtx);
            Assert.True(vm.FallbackAutoSelected);
        }

        // NVIDIA GPUs too old for CUDA (below compute capability 7.5, the-database/VideoJaNai#70)
        // count as no NVIDIA GPU: a fresh state takes DirectML there, and a saved CUDA choice says
        // why it can't run instead of failing in the engine build.
        static readonly VideoJaNai.Core.NvidiaGpu Gtx1080 = new("NVIDIA GeForce GTX 1080", 6, 1);
        static readonly VideoJaNai.Core.NvidiaGpu Rtx2080 = new("NVIDIA GeForce RTX 2080", 7, 5);
        static readonly VideoJaNai.Core.NvidiaGpu Rtx3080 = new("NVIDIA GeForce RTX 3080", 8, 6);

        static MainWindowViewModel LoadOn(string json, params VideoJaNai.Core.NvidiaGpu[] gpus)
        {
            var vm = (MainWindowViewModel)JsonConvert.DeserializeObject<object>(json, NewtonsoftJsonSuspensionDriver.Settings)!;
            vm.NvidiaGpus = gpus;
            foreach (var wf in vm.Workflows)
            {
                wf.Vm = vm;
            }
            vm.MigrateBackend();
            return vm;
        }

        [Fact]
        public void AnOldNvidiaGpuGetsDirectMl()
        {
            Assert.Equal(OnThisOs(Backend.DirectMl), Selected(LoadOn(State(null, false), Gtx1080)));
            Assert.Equal(Backend.Cuda, Selected(LoadOn(State(null, false), Gtx1080, Rtx3080), rtxInstalled: false));
            Assert.Equal(Backend.Cuda, Selected(LoadOn(State(null, false)), rtxInstalled: false));   // no NVIDIA GPU: as before

            // a saved CUDA choice stands, and says why it can't run
            var saved = LoadOn(State("false", false), Gtx1080);
            Assert.Equal(Backend.Cuda, Selected(saved, rtxInstalled: false));
            using (FakePythonService.WithoutTensorRtRtx())
            {
                var why = saved.CudaGpuProblemText();
                Assert.NotNull(why);
                Assert.StartsWith("CUDA needs an NVIDIA GeForce RTX 20 / GTX 16 series or newer GPU (compute capability 7.5+); " +
                                  "NVIDIA GeForce GTX 1080 is compute 6.1.", why);
                Assert.EndsWith(OperatingSystem.IsWindows() ? "Select DirectML in App Settings." : "CUDA only.", why);
                Assert.False(saved.CudaReady);
            }
            if (OperatingSystem.IsWindows())
            {
                saved.SetBackendDirectMl();
                Assert.Null(saved.CudaGpuProblemText());
            }
            Assert.Null(LoadOn(State("false", false), Gtx1080, Rtx3080).CudaGpuProblemText());
        }

        // Without TensorRT, CUDA runs on its built-in kernels alone on an RTX 30 series or newer GPU
        // (Windows and Linux): native is forced on, App Settings says what fails, and nothing is in the way.
        [Fact]
        public void WithoutTensorRtAnRtx30RunsTheBuiltInKernels()
        {
            using var _ = FakePythonService.WithoutTensorRt();
            var vm = LoadOn(State(null, false), Rtx3080);
            Assert.False(vm.UseDirectMl);
            Assert.Equal(Backend.Cuda, Selected(vm));
            Assert.True(vm.CudaNativeOnly);
            Assert.True(vm.CudaReady);
            Assert.True(vm.ShowCudaNote);
            Assert.False(vm.NativeKernelsSettingEnabled);
            Assert.Null(vm.CudaGpuProblemText());
            Assert.StartsWith("CUDA runs on its built-in kernels. TensorRT is optional", vm.CudaNoteText);
            Assert.EndsWith(OperatingSystem.IsLinux() ? "Run the AppImage with --tensorrt to add it." : "Add it from Components if you need it.", vm.CudaNoteText);
            vm.CurrentWorkflow!.UseNativeKernels = false;
            Assert.True(vm.CurrentJob().UseNativeKernels);

            // with an engine fallback chosen that isn't installed, it's still the kernels alone
            vm.SetFallbackTensorRt();
            Assert.True(vm.CudaNativeOnly);
        }

        // TensorRT-RTX installed, TensorRT not (Windows): CUDA's engines are its fallback's. With the
        // TensorRT fallback (a saved TensorRT choice) backend=CUDA can't use TensorRT-RTX, so it runs
        // the built-in kernels alone, and an RTX 20 series GPU needs TensorRT; Auto takes TensorRT-RTX.
        [Fact]
        public void TheEnginesAreTheChosenFallbacks()
        {
            Assert.SkipUnless(OperatingSystem.IsWindows(), "TensorRT-RTX is Windows only");
            using var _ = FakePythonService.WithTensorRtRtxOnly();

            var tensorRt = LoadOn(State("false", false, Rtx("false")), Rtx3080);
            Assert.Equal(Backend.Cuda, Selected(tensorRt));
            Assert.False(tensorRt.Cuda.EnginesInstalled);
            Assert.True(tensorRt.CudaNativeOnly);
            Assert.True(tensorRt.CudaReady);
            Assert.True(tensorRt.ShowCudaNote);
            tensorRt.CurrentWorkflow!.UseNativeKernels = false;
            Assert.True(tensorRt.CurrentJob().UseNativeKernels);

            var rtx20 = LoadOn(State("false", false, Rtx("false")), Rtx2080);
            Assert.False(rtx20.CudaReady);
            var why = rtx20.CudaGpuProblemText();
            Assert.StartsWith("NVIDIA GeForce RTX 2080 needs the TensorRT component", why);
            Assert.EndsWith("TensorRT-RTX is installed, so setting Engine fallback to Auto or TensorRT-RTX in App Settings also works.", why);
            // Auto (or TensorRT-RTX chosen): TensorRT-RTX's engines run it
            rtx20.SetFallbackAuto();
            Assert.Equal(Backend.CudaRtx, Selected(rtx20));
            Assert.True(rtx20.Cuda.EnginesInstalled);
            Assert.True(rtx20.CudaReady);
            Assert.False(rtx20.CudaNativeOnly);
            Assert.Null(rtx20.CudaGpuProblemText());
            rtx20.SetFallbackTensorRtRtx();
            Assert.True(rtx20.CudaReady);

            var auto = LoadOn(State(null, false), Rtx3080);
            Assert.Equal(Backend.CudaRtx, Selected(auto));
            Assert.False(auto.CudaNativeOnly);
        }

        // An RTX 20 series GPU needs TensorRT for CUDA: a saved or fresh CUDA says to install it;
        // only TensorRT turned down in setup makes a fresh state DirectML (TensorRT just missing, an
        // install that failed offline, doesn't decide the backend for good).
        [Fact]
        public void WithoutTensorRtAnRtx20NeedsIt()
        {
            using (FakePythonService.WithoutTensorRt())
            {
                var vm = LoadOn(State(null, false), Rtx2080);
                Assert.False(vm.UseDirectMl);
                Assert.False(vm.CudaReady);
                Assert.False(vm.CudaNativeOnly);
                var why = vm.CudaGpuProblemText();
                Assert.NotNull(why);
                Assert.Contains("TensorRT component", why);
                // the fake updater isn't installed: on Linux that's the AppImage, which has no Components page
                Assert.Contains(OperatingSystem.IsLinux() ? "Run the AppImage with --tensorrt" : "Install it in App Settings > Components", why);

                // next to an RTX 3080 the built-in kernels run on that one
                Assert.Null(LoadOn(State(null, false), Rtx2080, Rtx3080).CudaGpuProblemText());
                // TensorRT-RTX isn't installed: no hint about the engine fallback
                Assert.DoesNotContain("Engine fallback", why);
            }
            using (FakePythonService.WithoutTensorRt(declined: true))
            {
                Assert.Equal(OnThisOs(Backend.DirectMl), Selected(LoadOn(State(null, false), Rtx2080)));
                // a saved CUDA choice stands
                Assert.Equal(Backend.Cuda, Selected(LoadOn(State("false", false), Rtx2080)));
                // an RTX 3080 runs CUDA without it
                Assert.Equal(Backend.Cuda, Selected(LoadOn(State(null, false), Rtx3080)));
            }
        }
    }
}
