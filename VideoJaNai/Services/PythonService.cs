using Avalonia.Collections;
using ICSharpCode.SharpZipLib.Core;
using ICSharpCode.SharpZipLib.Zip;
using Splat;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace AnimeJaNaiConverterGui.Services
{
    public delegate void ProgressChanged(double percentage);

    // Resolves the libaji backend paths and the installed ONNX model list. (Formerly managed the
    // embedded Python / VapourSynth / vs-mlrt backend — that is gone; the native engine + its
    // component packs are installed by the Inno setup / VideoJaNaiUpdater.)
    public class PythonService : IPythonService
    {
        private readonly IUpdateManagerService _updateManagerService;

        public PythonService(IUpdateManagerService? updateManagerService = null)
        {
            _updateManagerService = updateManagerService ?? Locator.Current.GetService<IUpdateManagerService>()!;
        }

        // Installed (Inno): everything lives under the per-user install dir next to VideoJaNai.exe
        // (writable). Dev: a local .\backend folder.
        // Linux AppImage: the tree is a read-only mount, so AppRun points VIDEOJANAI_ROOT at it and
        // VIDEOJANAI_DATA_DIR at a writable copy of animejanai/ (models + engines, RIFE, conf).
        private static string? EnvDir(string name) =>
            Environment.GetEnvironmentVariable(name) is { Length: > 0 } dir ? dir : null;

        public string BackendDirectory => EnvDir("VIDEOJANAI_ROOT") ??
            ((_updateManagerService?.IsInstalled ?? false) ? _updateManagerService.InstallDir : Path.GetFullPath("backend"));
        public string AnimeJaNaiDirectory => EnvDir("VIDEOJANAI_DATA_DIR") ?? Path.Join(BackendDirectory, "animejanai");
        public string ModelsDirectory => Path.Join(AnimeJaNaiDirectory, "onnx");
        public string FfmpegDirectory => Path.Join(BackendDirectory, "ffmpeg");
        public string FfmpegPath => Path.GetFullPath(Path.Join(FfmpegDirectory, Exe("ffmpeg")));

        // libaji native engine paths. The engine binaries always live in the install tree.
        public string InferenceDirectory => Path.Join(BackendDirectory, "animejanai", "inference");
        public string RifeModelsDirectory => Path.Join(AnimeJaNaiDirectory, "rife");
        public string AjiEncodePath => Path.GetFullPath(Path.Join(InferenceDirectory, Exe("aji_encode")));
        // the TensorRT pack's trtexec in the shared pack store (aji-runtime.json), else the inference folder's
        public string TrtexecPath => RuntimePacks.TrtexecPath(InferenceDirectory);

        // "aji_encode" -> "aji_encode.exe" on Windows; Linux binaries carry no suffix.
        public static string Exe(string stem) => OperatingSystem.IsWindows() ? stem + ".exe" : stem;
        public string ConfPath => Path.Join(AnimeJaNaiDirectory, "animejanai.conf");

        // "Installed" means the updater's hardware setup ran: aji_encode (slim core) AND either the
        // TensorRT runtime (trtexec, which ships in the downloadable trt-runtime component pack, not
        // the core; an install from before components.json) or components.json. Checking only
        // aji_encode would always be true post-install and the first-run --auto component fallback
        // would never fire when the packs are missing.
        //
        // TensorRT is optional (non-NVIDIA GPUs run on DirectML, RTX 30 and newer on the core's
        // built-in CUDA kernels, and it can be turned down), so once the updater has done its
        // hardware setup (components.json recording the packs; a TensorRT decline alone doesn't count)
        // the install is complete without trtexec; otherwise --auto would re-run on every launch.
        public bool IsInferenceInstalled() => File.Exists(AjiEncodePath) &&
            (IsTensorRtInstalled() || ComponentsFile.SetupRan(BackendDirectory));

        public bool IsTensorRtInstalled() => File.Exists(TrtexecPath);
        // the trt-rtx component (Windows): aji_trtrtx.dll and the TensorRT-RTX runtime (the store's pack,
        // or in the inference folder)
        public bool IsTensorRtRtxInstalled() => RuntimePacks.TensorRtRtxInstalled(InferenceDirectory);
        public bool IsCudaNativeAvailable() => RuntimePacks.CudaNativeInstalled(InferenceDirectory);
        // components.json next to animejanai/: the tree's root, or the AppImage's writable data folder,
        // where AppRun --no-tensorrt keeps the mark
        public bool IsTensorRtDeclined() =>
            RuntimePacks.TensorRtDeclined(Path.GetDirectoryName(Path.GetFullPath(AnimeJaNaiDirectory)) ?? BackendDirectory);
        public bool AreModelsInstalled() => Directory.Exists(ModelsDirectory) && Directory.GetFiles(ModelsDirectory).Length > 0;
        public bool IsFfmpegInstalled() => File.Exists(FfmpegPath);

        public void ExtractZip(string archivePath, string outFolder, ProgressChanged progressChanged)
        {
            using var fsInput = File.OpenRead(archivePath);
            using var zf = new ZipFile(fsInput);
            for (var i = 0; i < zf.Count; i++)
            {
                ZipEntry zipEntry = zf[i];
                if (!zipEntry.IsFile)
                {
                    continue;
                }
                var fullZipToPath = Path.Combine(outFolder, zipEntry.Name);
                var directoryName = Path.GetDirectoryName(fullZipToPath);
                if (directoryName?.Length > 0)
                {
                    Directory.CreateDirectory(directoryName);
                }
                var buffer = new byte[4096];
                using var zipStream = zf.GetInputStream(zipEntry);
                using Stream fsOutput = File.Create(fullZipToPath);
                StreamUtils.Copy(zipStream, fsOutput, buffer);
                progressChanged?.Invoke(Math.Round((double)i / zf.Count * 100, 0));
            }
        }

        private AvaloniaList<string>? _allModels;

        public AvaloniaList<string> AllModels
        {
            get
            {
                if (_allModels == null)
                {
                    try
                    {
                        // The libaji engine consumes ONNX models only.
                        var models = new AvaloniaList<string>(Directory.GetFiles(ModelsDirectory).Where(filename =>
                            Path.GetExtension(filename).Equals(".onnx", StringComparison.CurrentCultureIgnoreCase))
                        .Select(filename => Path.GetFileName(filename))
                        .Order().ToList());

                        Debug.WriteLine($"GetAllModels: {models.Count}");
                        _allModels = models;
                    }
                    catch (DirectoryNotFoundException)
                    {
                        Debug.WriteLine($"GetAllModels: DirectoryNotFoundException");
                        return [];
                    }
                }

                return _allModels;
            }
        }
    }
}
