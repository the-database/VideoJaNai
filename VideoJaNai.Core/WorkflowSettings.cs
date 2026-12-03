using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace VideoJaNai.Core
{
    // A workflow's settings that shape a run, as plain data: the fields of the GUI's UpscaleWorkflow
    // (same names, same defaults), which the GUI copies in (UpscaleWorkflow.ToSettings) and the
    // command line reads from appstate2.json / an exported .awf (AppState) or builds from its own
    // settings. Both then go through EncodeJob.FromWorkflow, so a workflow runs the same everywhere.
    public sealed class WorkflowSettings
    {
        public string WorkflowName { get; set; } = string.Empty;

        // 0: one input video (InputFilePath), otherwise a folder (InputFolderPath)
        public int SelectedTabIndex { get; set; }
        public string InputFilePath { get; set; } = string.Empty;
        public string InputFolderPath { get; set; } = string.Empty;
        public string OutputFilename { get; set; } = "%filename%-animejanai.mkv";
        public string OutputFolderPath { get; set; } = string.Empty;
        public bool OverwriteExistingVideos { get; set; }
        // finish a video with damaged frames (TV recordings, incomplete downloads), listing them,
        // instead of failing it at the first
        public bool FinishDamagedVideos { get; set; }

        // empty (or the legacy bundled default): this PC's default encoder
        public string FfmpegVideoSettings { get; set; } = string.Empty;
        public string Deinterlace { get; set; } = "off";
        public string SquarePixels { get; set; } = "off";
        public string OutputPixFmt { get; set; } = "yuv420p10";
        public string TrtEngineSettings { get; set; } = TrtEngine.DefaultSettings;
        public int? FinalResizeHeight { get; set; } = 0;
        public int? FinalResizeFactor { get; set; } = 100;

        public List<ModelSettings> UpscaleSettings { get; set; } = [];
        public bool EnableUpscale { get; set; } = true;
        // aji_encode's held-frame reuse: a frame that is the same picture as the last upscaled one
        // (a held drawing, a still shot) gets that upscale again instead of its own. On by default,
        // and in workflows saved before the setting existed; aji_encode itself turns it off where it
        // doesn't apply (RIFE, a temporal chain).
        public bool ReuseHeldFrames { get; set; } = true;
        // libaji's native GPU kernels (RTX 30 and newer) for the models that have them, instead of
        // TensorRT engines. On by default, and in workflows saved before the setting existed; off
        // writes [global] native=off into the conf. DirectML ignores it.
        public bool UseNativeKernels { get; set; } = true;

        public bool EnableTemporalFix { get; set; }
        public int? TemporalFixStrength { get; set; } = 2;
        public decimal? TemporalFixSceneThreshold { get; set; } = ModelSettings.DefaultTemporalSceneThreshold;
        public bool TemporalFixBeforeUpscale { get; set; }

        public bool EnableRife { get; set; }
        public string RifeModel { get; set; } = "RIFE 4.22";
        public bool RifeEnsemble { get; set; }
        public int? RifeFactorNumerator { get; set; } = 2;
        public int? RifeFactorDenominator { get; set; } = 1;
        public decimal? RifeSceneDetectThreshold { get; set; } = 0.150M;
        public bool RifeBeforeUpscale { get; set; } = true;

        public bool UsesDefaultEncoder =>
            string.IsNullOrWhiteSpace(FfmpegVideoSettings) ||
            FfmpegVideoSettings.Trim() == EncoderPresets.LegacyDefaultSettings;
    }

    public sealed class ModelSettings
    {
        public const decimal DefaultTemporalSceneThreshold = 0.150M;

        public string OnnxModelPath { get; set; } = string.Empty;
        public int? ResizeHeightBeforeUpscale { get; set; } = 0;
        public decimal? ResizeFactorBeforeUpscale { get; set; } = 100;
        public decimal? TemporalSceneThreshold { get; set; } = DefaultTemporalSceneThreshold;
    }

    // TensorRT engine-build settings (trtexec-style flags, also read by TensorRT-RTX).
    public static class TrtEngine
    {
        // Must stay byte-for-byte equal to libaji's DEFAULT_TRT_ENGINE_SETTINGS, so the conf can
        // leave it out (write-minimal, like AnimeJaNaiConfEditor).
        public const string DefaultSettings =
            "--builderOptimizationLevel=5 --optShapes=input:%video_resolution% --skipInference";

        // Settings saved by older versions: strip flags that are dead on TensorRT 11 (libaji's
        // sanitize_settings_trt11 removes them before building anyway), keeping everything else.
        public static string Normalize(string settings)
        {
            if (string.IsNullOrWhiteSpace(settings))
            {
                return settings;
            }
            settings = Regex.Replace(settings, @"\s*--(?:fp16|bf16|int8|best|buildOnly|stronglyTyped)\b", "");
            settings = Regex.Replace(settings, @"\s*--(?:inputIOFormats|outputIOFormats|tacticSources)=\S+", "");
            return Regex.Replace(settings, @"\s+", " ").Trim();
        }
    }

    public static class Platform
    {
        // DirectML and TensorRT-RTX ship for Windows only; elsewhere both run on TensorRT.
        public static bool DirectMlAvailable => OperatingSystem.IsWindows();
        public static bool TensorRtRtxAvailable => OperatingSystem.IsWindows();

        // Whether CUDA needs the TensorRT component even where the built-in CUDA kernels could run
        // without it. True on Linux for now: the aji_encode VideoJaNai ships there loads the CUDA
        // runtime (libcudart) from the TensorRT pack. libaji v0.35.1 links it statically into
        // aji_encode; set this to false when VideoJaNai pins that release. On Windows nothing needs
        // the TensorRT pack's CUDA runtime.
        public static bool CudaNeedsTensorRt => !OperatingSystem.IsWindows();

        // "aji_encode" -> "aji_encode.exe" on Windows; Linux binaries carry no suffix.
        public static string Exe(string stem) => OperatingSystem.IsWindows() ? stem + ".exe" : stem;
    }
}
