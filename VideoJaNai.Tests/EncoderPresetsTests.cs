using System;
using AnimeJaNaiConverterGui.Services;
using Newtonsoft.Json;
using Splat;
using System.Linq;
using VideoJaNai.ViewModels;
using Xunit;

namespace VideoJaNai.Tests
{
    // The Output section's encoder rows: what `aji_encode --probe-encoders` found decides which
    // encoders are listed, a workflow nobody picked an encoder for follows the upscaling GPU, and a
    // pick is never changed for the person.
    public class EncoderPresetsTests
    {
        static EncoderPresetsTests()
        {
            Locator.CurrentMutable.RegisterConstant<IPythonService>(new FakePythonService());
            Locator.CurrentMutable.RegisterConstant<IUpdateManagerService>(new FakeUpdateManagerService());
        }

        // RTX 5090 + i9-13900K's UHD 770, as probed
        const string NvidiaIntelProbe = """
            GPU index=0 vendor=nvidia default=1 name=NVIDIA GeForce RTX 5090
            GPU index=1 vendor=intel default=0 name=Intel(R) UHD Graphics 770
            ENCODER name=hevc_nvenc yuv420p=1 yuv420p10=1
            ENCODER name=h264_nvenc yuv420p=1 yuv420p10=1
            ENCODER name=av1_nvenc yuv420p=1 yuv420p10=1
            ENCODER name=hevc_amf yuv420p=0 yuv420p10=0
            ENCODER name=h264_amf yuv420p=0 yuv420p10=0
            ENCODER name=av1_amf yuv420p=0 yuv420p10=0
            ENCODER name=hevc_qsv yuv420p=1 yuv420p10=1
            ENCODER name=h264_qsv yuv420p=1 yuv420p10=0
            ENCODER name=av1_qsv yuv420p=0 yuv420p10=0
            """;

        // a Radeon-only PC (DirectML)
        const string AmdProbe = """
            GPU index=0 vendor=amd default=1 name=AMD Radeon RX 7800 XT
            ENCODER name=hevc_nvenc yuv420p=0 yuv420p10=0
            ENCODER name=av1_nvenc yuv420p=0 yuv420p10=0
            ENCODER name=hevc_amf yuv420p=1 yuv420p10=1
            ENCODER name=av1_amf yuv420p=1 yuv420p10=1
            ENCODER name=hevc_qsv yuv420p=0 yuv420p10=0
            ENCODER name=av1_qsv yuv420p=0 yuv420p10=0
            """;

        static MainWindowViewModel Load(string? probe, bool directMl, string? ffmpegSettings = null, string pixFmt = "yuv420p10")
        {
            var json = $$"""
                {
                  "$type": "VideoJaNai.ViewModels.MainWindowViewModel, VideoJaNai",
                  "UseDirectMl": {{(directMl ? "true" : "false")}},
                  "Workflows": {
                    "$type": "Avalonia.Collections.AvaloniaList`1[[VideoJaNai.ViewModels.UpscaleWorkflow, VideoJaNai]], Avalonia.Base",
                    "$values": [
                      {
                        "$type": "VideoJaNai.ViewModels.UpscaleWorkflow, VideoJaNai",
                        "WorkflowName": "Workflow 1",
                        "WorkflowIndex": 0,
                        {{(ffmpegSettings is null ? "" : $"\"FfmpegVideoSettings\": {JsonConvert.ToString(ffmpegSettings)},")}}
                        "OutputPixFmt": "{{pixFmt}}"
                      }
                    ]
                  },
                  "SelectedWorkflowIndex": 0
                }
                """;
            var vm = (MainWindowViewModel)JsonConvert.DeserializeObject<object>(json, NewtonsoftJsonSuspensionDriver.Settings)!;
            foreach (var wf in vm.Workflows)
            {
                wf.Vm = vm;
            }
            vm.EncoderProbeOutput = probe;
            return vm;
        }

        static string[] Labels(System.Collections.Generic.IEnumerable<EncoderChoice> choices) => choices.Select(c => c.Label).ToArray();

        [Fact]
        public void ProbeIsParsed()
        {
            var p = EncoderProbe.Parse(NvidiaIntelProbe)!;
            Assert.Equal(EncoderGroup.Nvidia, p.DefaultGpuVendor);
            Assert.Equal("Intel(R) UHD Graphics 770", p.Gpus[1].Name);
            Assert.True(p.Opens("hevc_qsv", tenBit: true));
            Assert.True(p.Opens("h264_qsv", tenBit: false));
            Assert.False(p.Opens("h264_qsv", tenBit: true));
            Assert.False(p.Opens("av1_qsv"));
            Assert.True(p.Opens("libx265"));          // untested: software
            Assert.False(p.Tested("libx265"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("unknown arg: --probe-encoders\naji_encode --input <f> --output <f> ...")]
        public void NoProbeWithoutEncoderLines(string? output) => Assert.Null(EncoderProbe.Parse(output));

        [Fact]
        public void TensorRtListsTheNvidiaGpuAndCpu()
        {
            var wf = Load(NvidiaIntelProbe, directMl: false).Workflows[0];
            Assert.Equal(["NVIDIA GPU", "CPU"], Labels(wf.EncoderGroupChoices));
            Assert.Equal(["HEVC", "AV1", "Lossless"], Labels(wf.CodecChoices));
            Assert.True(wf.ShowOtherGpuEncodersOption);
        }

        [Fact]
        public void OtherGpusAreListedOnRequestAndOnlyIfTheyWork()
        {
            var vm = Load(NvidiaIntelProbe, directMl: false);
            vm.ShowOtherGpuEncoders = true;
            var wf = vm.Workflows[0];
            Assert.Equal(["NVIDIA GPU", "Intel GPU", "CPU"], Labels(wf.EncoderGroupChoices));    // no AMD: AMF failed
            wf.SelectEncoderGroup(EncoderGroup.Intel);
            Assert.Equal(["HEVC"], Labels(wf.CodecChoices));                                     // no AV1 on a UHD 770
        }

        [Fact]
        public void DefaultFollowsTheUpscalingGpu()
        {
            // DirectML behaviour; elsewhere the backend stays TensorRT
            Assert.SkipUnless(OperatingSystem.IsWindows(), "DirectML is Windows only");
            Assert.Same(EncoderPresets.NvencHevc, Load(NvidiaIntelProbe, directMl: false).Workflows[0].SelectedPreset);
            Assert.Same(EncoderPresets.AmfHevc, Load(AmdProbe, directMl: true).Workflows[0].SelectedPreset);
            // DirectML on an AMD GPU whose encoder doesn't open: the CPU
            Assert.Same(EncoderPresets.X265, Load(AmdProbe.Replace("hevc_amf yuv420p=1 yuv420p10=1", "hevc_amf yuv420p=0 yuv420p10=0"),
                                                  directMl: true).Workflows[0].SelectedPreset);
        }

        [Fact]
        public void TheOldBundledDefaultIsADefaultToo()
        {
            // DirectML behaviour; elsewhere the backend stays TensorRT
            Assert.SkipUnless(OperatingSystem.IsWindows(), "DirectML is Windows only");
            var wf = Load(AmdProbe, directMl: true, ffmpegSettings: EncoderPresets.LegacyDefaultSettings).Workflows[0];
            Assert.True(wf.UsesDefaultEncoder);
            Assert.Same(EncoderPresets.AmfHevc, wf.SelectedPreset);
            Assert.StartsWith("hevc_amf ", wf.EffectiveFfmpegVideoSettings);
        }

        [Fact]
        public void WithoutAProbeEncodersAreAsBefore()
        {
            var wf = Load(null, directMl: false).Workflows[0];
            Assert.Same(EncoderPresets.NvencHevc, wf.SelectedPreset);
            Assert.Equal(["NVIDIA GPU", "CPU"], Labels(wf.EncoderGroupChoices));
            Assert.Equal(["HEVC", "Lossless"], Labels(wf.CodecChoices));
        }

        [Fact]
        public void AnUnavailablePickIsKeptAndReported()
        {
            var vm = Load(AmdProbe, directMl: true, ffmpegSettings: EncoderPresets.NvencHevc.Settings);
            var wf = vm.Workflows[0];
            Assert.Same(EncoderPresets.NvencHevc, wf.SelectedPreset);
            Assert.Contains("NVIDIA GPU", Labels(wf.EncoderGroupChoices));                       // still shown, selected
            wf.Validate();
            Assert.False(wf.Valid);
            Assert.Contains("NVENC HEVC isn't available on this PC", vm.ValidationText);
        }

        [Fact]
        public void TenBitTheEncoderCantDoIsReported()
        {
            var vm = Load(NvidiaIntelProbe, directMl: false, ffmpegSettings: "h264_qsv -preset medium");
            var wf = vm.Workflows[0];
            Assert.Null(wf.SelectedPreset);                                                      // custom
            Assert.Equal(EncoderGroup.Intel, wf.SelectedEncoderGroup);
            Assert.False(wf.Output10BitEnabled);
            wf.Validate();
            Assert.Contains("can't encode 10-bit", vm.ValidationText);
        }

        [Fact]
        public void SwitchingEncoderKeepsTheKindOfCodec()
        {
            var vm = Load(NvidiaIntelProbe, directMl: false);
            var wf = vm.Workflows[0];
            wf.SelectPreset(EncoderPresets.NvencLossless);
            wf.SelectEncoderGroup(EncoderGroup.Cpu);
            Assert.Same(EncoderPresets.Ffv1, wf.SelectedPreset);
            wf.SelectEncoderGroup(EncoderGroup.Nvidia);
            Assert.Same(EncoderPresets.NvencLossless, wf.SelectedPreset);
            wf.SelectPreset(EncoderPresets.NvencAv1);
            wf.SelectEncoderGroup(EncoderGroup.Cpu);
            Assert.Same(EncoderPresets.X265, wf.SelectedPreset);                                // no CPU AV1 preset: the first
            Assert.False(wf.UsesDefaultEncoder);
        }

        [Fact]
        public void PickingAGpuEncoderLeaves444()
        {
            var vm = Load(NvidiaIntelProbe, directMl: false, ffmpegSettings: EncoderPresets.X265.Settings, pixFmt: "yuv444p10");
            var wf = vm.Workflows[0];
            Assert.True(wf.Output444Enabled);
            wf.SelectEncoderGroup(EncoderGroup.Nvidia);
            Assert.Same(EncoderPresets.NvencHevc, wf.SelectedPreset);
            Assert.Equal("yuv420p10", wf.OutputPixFmt);
            Assert.False(wf.Output444Enabled);
        }

        // ---- GPU choice ----------------------------------------------------------------------

        const string RtxId = "9223372036854776064", UhdId = "9223372036854775810";

        // the same PC, probed by an aji_encode with --device (animejanai-inference 0.22.0+)
        static readonly string NvidiaIntelProbeWithIds = NvidiaIntelProbe
            .Replace("default=1 name=NVIDIA", $"default=1 id={RtxId} name=NVIDIA")
            .Replace("default=0 name=Intel", $"default=0 id={UhdId} name=Intel");

        static string Auto(string? name = null) => name is null
            ? VideoJaNai.Lang.Resources.GpuAutoLabel
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, VideoJaNai.Lang.Resources.GpuAutoNamedLabel, name);

        [Fact]
        public void ProbeIdsAreParsed()
        {
            var p = EncoderProbe.Parse(NvidiaIntelProbeWithIds)!;
            Assert.Equal(RtxId, p.Gpus[0].Id);
            Assert.Equal("Intel(R) UHD Graphics 770", p.Gpus[1].Name);
            Assert.Null(EncoderProbe.Parse(NvidiaIntelProbe)!.Gpus[0].Id);
        }

        [Fact]
        public void DirectMlOffersEveryGpuAndAutoNamesItsGpu()
        {
            // DirectML behaviour; elsewhere the backend stays TensorRT
            Assert.SkipUnless(OperatingSystem.IsWindows(), "DirectML is Windows only");
            var vm = Load(NvidiaIntelProbeWithIds, directMl: true);
            Assert.True(vm.GpuChoiceVisible);
            Assert.True(vm.GpuChoiceEnabled);
            Assert.Equal([Auto("NVIDIA GeForce RTX 5090"), "NVIDIA GeForce RTX 5090", "Intel(R) UHD Graphics 770"], vm.GpuChoices);
            Assert.Equal(0, vm.SelectedGpuChoiceIndex);
            Assert.Null(vm.ChosenGpu);
        }

        [Fact]
        public void TheEncodersFollowTheChosenGpu()
        {
            // DirectML behaviour; elsewhere the backend stays TensorRT
            Assert.SkipUnless(OperatingSystem.IsWindows(), "DirectML is Windows only");
            var vm = Load(NvidiaIntelProbeWithIds, directMl: true);
            vm.SelectedGpuChoiceIndex = 2;
            Assert.Equal(UhdId, vm.ChosenGpu?.Id);
            Assert.Equal((UhdId, "Intel(R) UHD Graphics 770", 1), (vm.SelectedGpuId, vm.SelectedGpuName, vm.SelectedGpuPosition));
            Assert.Equal(EncoderGroup.Intel, vm.InferenceGpuVendor);
            Assert.Same(EncoderPresets.QsvHevc, vm.Workflows[0].SelectedPreset);
            vm.SelectedGpuChoiceIndex = 0;
            Assert.Null(vm.SelectedGpuId);
            Assert.Same(EncoderPresets.NvencHevc, vm.Workflows[0].SelectedPreset);
        }

        [Fact]
        public void CudaOnlyOffersNvidiaGpus()
        {
            // DirectML behaviour; elsewhere the backend stays TensorRT
            Assert.SkipUnless(OperatingSystem.IsWindows(), "DirectML is Windows only");
            var vm = Load(NvidiaIntelProbeWithIds, directMl: true);
            vm.SelectedGpuChoiceIndex = 2;          // the UHD 770, then a backend it can't run
            vm.SetBackendCuda();
            Assert.True(vm.GpuChoiceVisible);       // one NVIDIA GPU: shown, named, nothing to choose
            Assert.False(vm.GpuChoiceEnabled);
            Assert.Equal([Auto("NVIDIA GeForce RTX 5090"), "NVIDIA GeForce RTX 5090"], vm.GpuChoices);
            Assert.Equal(0, vm.SelectedGpuChoiceIndex);
            Assert.Null(vm.ChosenGpu);              // so Auto, and no --device
            Assert.Equal(EncoderGroup.Nvidia, vm.InferenceGpuVendor);
            vm.SetBackendDirectMl();
            Assert.Equal(UhdId, vm.ChosenGpu?.Id);  // the choice is kept for DirectML
        }

        [Fact]
        public void NoChoiceFromAnAjiEncodeWithoutDevice()
        {
            var vm = Load(NvidiaIntelProbe, directMl: true);
            Assert.False(vm.GpuChoiceVisible);
            Assert.Empty(vm.BackendGpus);
        }

        [Fact]
        public void ASavedGpuWhoseIdIsGoneIsFoundByNameElseAuto()
        {
            var gpus = EncoderProbe.Parse(NvidiaIntelProbeWithIds)!.Gpus;
            Assert.Equal(UhdId, EncoderProbe.Find(gpus, "123", "Intel(R) UHD Graphics 770", 1)?.Id);
            Assert.Equal(UhdId, EncoderProbe.Find(gpus, "123", "Intel(R) UHD Graphics 770", 5)?.Id);
            Assert.Null(EncoderProbe.Find(gpus, "123", "Radeon RX 7800 XT", 0));
            Assert.Null(EncoderProbe.Find(gpus, null, null, -1));
        }

        [Fact]
        public void IdenticalCardsAreToldApartAndFoundAgainByPosition()
        {
            var probe = """
                GPU index=0 vendor=nvidia default=1 id=9223372036854776064 name=NVIDIA GeForce RTX 3060
                GPU index=1 vendor=nvidia default=0 id=9223372036854785280 name=NVIDIA GeForce RTX 3060
                ENCODER name=hevc_nvenc yuv420p=1 yuv420p10=1
                """;
            var vm = Load(probe, directMl: false);
            Assert.Equal([Auto(), "NVIDIA GeForce RTX 3060 (#6064)", "NVIDIA GeForce RTX 3060 (#5280)"], vm.GpuChoices);
            var gpus = vm.Probe!.Gpus;
            // the second card moved slot: its new id is unknown, its position still names it
            Assert.Equal(gpus[1], EncoderProbe.Find(gpus, "1", "NVIDIA GeForce RTX 3060", 1));
        }

        // ---- integrated graphics ----------------------------------------------------------------

        // a Ryzen laptop as Windows lists it: the iGPU drives the display, so it comes first
        const string RyzenLaptopProbe = """
            GPU index=0 vendor=amd default=0 integrated=1 id=9223372036854781696 name=AMD Radeon(TM) Graphics
            GPU index=1 vendor=amd default=1 integrated=0 id=9223372036854775808 name=AMD Radeon RX 7600S
            ENCODER name=hevc_amf yuv420p=1 yuv420p10=1
            """;

        static string Integrated(string name) =>
            string.Format(System.Globalization.CultureInfo.CurrentCulture, VideoJaNai.Lang.Resources.GpuIntegratedLabel, name);

        [Fact]
        public void IntegratedGpusAreListedLastAndMarked()
        {
            // DirectML behaviour; elsewhere the backend stays TensorRT
            Assert.SkipUnless(OperatingSystem.IsWindows(), "DirectML is Windows only");
            var vm = Load(RyzenLaptopProbe, directMl: true);
            Assert.True(vm.Probe!.Gpus[0].Integrated);
            Assert.Null(EncoderProbe.Parse(NvidiaIntelProbeWithIds)!.Gpus[1].Integrated);   // older aji_encode
            Assert.Equal([Auto("AMD Radeon RX 7600S"), "AMD Radeon RX 7600S", Integrated("AMD Radeon(TM) Graphics")],
                         vm.GpuChoices);
            Assert.False(vm.GpuChoiceIntegratedWarning);
        }

        [Fact]
        public void ChoosingIntegratedGraphicsOverAGraphicsCardWarns()
        {
            // DirectML behaviour; elsewhere the backend stays TensorRT
            Assert.SkipUnless(OperatingSystem.IsWindows(), "DirectML is Windows only");
            var vm = Load(RyzenLaptopProbe, directMl: true);
            vm.SelectedGpuChoiceIndex = 2;
            Assert.Equal("AMD Radeon(TM) Graphics", vm.ChosenGpu?.Name);
            Assert.True(vm.GpuChoiceIntegratedWarning);
            vm.SelectedGpuChoiceIndex = 1;
            Assert.False(vm.GpuChoiceIntegratedWarning);
            // a PC with only integrated graphics has nothing better to pick
            var igpuOnly = Load("""
                GPU index=0 vendor=intel default=1 integrated=1 id=9223372036854775810 name=Intel(R) UHD Graphics 770
                ENCODER name=hevc_qsv yuv420p=1 yuv420p10=1
                """, directMl: true);
            Assert.False(igpuOnly.GpuChoiceEnabled);
            Assert.False(igpuOnly.GpuChoiceIntegratedWarning);
        }

        // ---- component packs follow the chosen GPU ---------------------------------------------

        const string AdaId = "9223372036854776064", BlackwellId = "9223372036854785280";

        // an RTX 4090 + RTX 5050 PC
        const string TwoNvidiaProbe = $"""
            GPU index=0 vendor=nvidia default=1 id={AdaId} name=NVIDIA GeForce RTX 4090
            GPU index=1 vendor=nvidia default=0 id={BlackwellId} name=NVIDIA GeForce RTX 5050
            ENCODER name=hevc_nvenc yuv420p=1 yuv420p10=1
            """;

        [Fact]
        public void AutoInstallsPacksForEveryNvidiaGpu()
        {
            Assert.Equal("", Load(TwoNvidiaProbe, directMl: false).ComponentGpusArgument);
            Assert.Equal("", Load(NvidiaIntelProbeWithIds, directMl: true).ComponentGpusArgument);
        }

        [Fact]
        public void AChosenGpuGetsOnlyItsOwnPacks()
        {
            // DirectML behaviour; elsewhere the backend stays TensorRT
            Assert.SkipUnless(OperatingSystem.IsWindows(), "DirectML is Windows only");
            var vm = Load(TwoNvidiaProbe, directMl: false);
            vm.SelectedGpuChoiceIndex = 1;
            Assert.Equal($" --gpus {AdaId}", vm.ComponentGpusArgument);
            // DirectML needs no packs, whatever GPU it runs on
            var dml = Load(NvidiaIntelProbeWithIds, directMl: true);
            dml.SelectedGpuChoiceIndex = 1;
            Assert.Equal(" --gpus none", dml.ComponentGpusArgument);
        }

        // TensorRT is optional where the built-in CUDA kernels run (RTX 30 and newer), and stays
        // recommended where CUDA needs it (RTX 20 / GTX 16 series)
        [Fact]
        public void TensorRtIsOptionalWhereTheBuiltInKernelsRun()
        {
            var native = new ComponentItem("trt-runtime", 1, installed: false, recommended: true, preselect: true);
            Assert.Equal("optional", native.StateText);
            Assert.StartsWith("Optional.", native.Description);
            Assert.Equal("optional", new ComponentItem("trt-sm86", 1, installed: false, recommended: true, preselect: true).StateText);
            Assert.Equal("recommended", new ComponentItem("trt-runtime", 1, installed: false, recommended: true, preselect: true,
                                                          tensorRtRequired: true).StateText);
            Assert.Equal("not selected", new ComponentItem("trt-runtime", 1, installed: false, recommended: true, preselect: false,
                                                           declined: true).StateText);
        }

        [Fact]
        public void MissingKernelsForTheChosenGpuAreReported()
        {
            var vm = Load(TwoNvidiaProbe, directMl: false);
            vm.SetBackendCuda();
            vm.SetFallbackTensorRt();
            vm.SelectedGpuChoiceIndex = 2;          // the 5050, whose kernels aren't installed
            vm.Components = [new ComponentItem("trt-runtime", 1, installed: true, recommended: true, preselect: true),
                             new ComponentItem("trt-sm89", 1, installed: true, recommended: false, preselect: true),
                             new ComponentItem("trt-sm120", 1, installed: false, recommended: true, preselect: true)];
            Assert.Null(vm.TensorRtKernelsMissingText());               // listed for another choice: not known yet
            vm.ComponentsListedFor = vm.ComponentGpusArgument;
            var text = vm.TensorRtKernelsMissingText();
            Assert.Contains("NVIDIA GeForce RTX 5050", text);
            Assert.Contains(ComponentItem.TitleFor("trt-sm120"), text);
            vm.SelectedGpuChoiceIndex = 0;                              // Auto: no such check
            vm.ComponentsListedFor = vm.ComponentGpusArgument;
            Assert.Null(vm.TensorRtKernelsMissingText());
        }

        // The App Settings GPU list, bound as MainWindow.axaml binds it: replacing its items when the
        // backend changes must not clear the choice.
        [Avalonia.Headless.XUnit.AvaloniaFact]
        public void TheGpuListKeepsItsChoiceAcrossABackendChange()
        {
            // DirectML behaviour; elsewhere the backend stays TensorRT
            Assert.SkipUnless(OperatingSystem.IsWindows(), "DirectML is Windows only");
            var vm = Load(NvidiaIntelProbeWithIds, directMl: true);
            var list = new Avalonia.Controls.ComboBox { DataContext = vm };
            list.Bind(Avalonia.Controls.ItemsControl.ItemsSourceProperty, new Avalonia.Data.Binding(nameof(vm.GpuChoices)));
            list.Bind(Avalonia.Controls.Primitives.SelectingItemsControl.SelectedIndexProperty,
                      new Avalonia.Data.Binding(nameof(vm.SelectedGpuChoiceIndex)) { Mode = Avalonia.Data.BindingMode.TwoWay });
            var window = new Avalonia.Controls.Window { Content = list };
            window.Show();

            list.SelectedIndex = 2;
            Assert.Equal(UhdId, vm.SelectedGpuId);
            vm.SetBackendCuda();
            window.UpdateLayout();
            Assert.Equal(UhdId, vm.SelectedGpuId);
            vm.SetBackendDirectMl();
            window.UpdateLayout();
            Assert.Equal(2, list.SelectedIndex);
            Assert.Equal(UhdId, vm.ChosenGpu?.Id);
        }

        // First launch: the list is bound before the probe has run, then the probe's GPUs arrive. The
        // list must show Auto, not come up empty.
        [Avalonia.Headless.XUnit.AvaloniaFact]
        public void TheGpuListShowsAutoWhenTheProbeArrivesLate()
        {
            var vm = Load(null, directMl: false);
            var list = new Avalonia.Controls.ComboBox { DataContext = vm };
            list.Bind(Avalonia.Controls.ItemsControl.ItemsSourceProperty, new Avalonia.Data.Binding(nameof(vm.GpuChoices)));
            list.Bind(Avalonia.Controls.Primitives.SelectingItemsControl.SelectedIndexProperty,
                      new Avalonia.Data.Binding(nameof(vm.SelectedGpuChoiceIndex)) { Mode = Avalonia.Data.BindingMode.TwoWay });
            list.Bind(Avalonia.Visual.IsVisibleProperty, new Avalonia.Data.Binding(nameof(vm.GpuChoiceVisible)));
            var window = new Avalonia.Controls.Window { Content = list };
            window.Show();
            window.UpdateLayout();

            vm.EncoderProbeOutput = NvidiaIntelProbeWithIds;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(0, list.SelectedIndex);
            Assert.Equal(Auto("NVIDIA GeForce RTX 5090"), list.SelectedItem);
        }

        [Fact]
        public void TypedSettingsBecomeTheWorkflowsOwn()
        {
            var wf = Load(NvidiaIntelProbe, directMl: false).Workflows[0];
            Assert.Equal(EncoderPresets.NvencHevc.Settings, wf.FfmpegVideoSettingsText);
            wf.FfmpegVideoSettingsText = "libx265 -crf 18 -preset medium";
            Assert.False(wf.UsesDefaultEncoder);
            Assert.Null(wf.SelectedPreset);
            Assert.Equal(EncoderGroup.Cpu, wf.SelectedEncoderGroup);
            Assert.Equal("libx265 -crf 18 -preset medium", wf.EffectiveFfmpegVideoSettings);
        }
    }
}
