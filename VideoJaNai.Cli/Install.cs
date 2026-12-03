using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using VideoJaNai.Core;

namespace VideoJaNai.Cli
{
    // Where the engine is: a VideoJaNai tree's animejanai folder (inference/ with aji_encode and its
    // runtime, onnx/ with the models and engines, rife/). The command line's own is next to the
    // program, completed by `videojanai setup`; without that, on Windows, an installed VideoJaNai's.
    public sealed class Install
    {
        public string AnimeJaNaiDirectory { get; }
        public AjiPaths Paths { get; }

        private Install(string animeJaNaiDirectory, string confPath, string? inferenceDirectory = null)
        {
            AnimeJaNaiDirectory = animeJaNaiDirectory;
            var paths = AjiPaths.ForAnimeJaNaiFolder(animeJaNaiDirectory, confPath);
            Paths = inferenceDirectory is null ? paths : paths with
            {
                InferenceDirectory = inferenceDirectory,
                AjiEncodePath = Path.Join(inferenceDirectory, Platform.Exe("aji_encode")),
                TrtexecPath = RuntimePacks.TrtexecPath(inferenceDirectory),
            };
        }

        // an install running this aji_encode (tests)
        internal Install(AjiPaths paths)
        {
            AnimeJaNaiDirectory = Path.GetDirectoryName(paths.InferenceDirectory) ?? paths.InferenceDirectory;
            Paths = paths;
        }

        public static string ExeDir => AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, '/');

        public static string? GuiInstallDir =>
            OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("LOCALAPPDATA") is { Length: > 0 } local
                ? Path.Join(local, "Programs", "VideoJaNai")
                : null;

        // A tree's root (where components.json, the updater and animejanai/ are) is usable once its
        // components are set up: the TensorRT runtime is there (in the tree, or the shared pack store's
        // that aji-runtime.json names), or the updater's hardware setup ran (a PC without an NVIDIA GPU
        // needs no packs, DirectML and the built-in CUDA kernels ship in the core, and TensorRT may
        // have been turned down; a components.json with only that decline doesn't count).
        public static bool IsSetUp(string root) =>
            File.Exists(Path.Join(root, "animejanai", "inference", Platform.Exe("aji_encode"))) &&
            (File.Exists(RuntimePacks.TrtexecPath(Path.Join(root, "animejanai", "inference"))) ||
             ComponentsFile.SetupRan(root));

        // --aji-dir: an animejanai folder, its inference folder, or a tree root.
        public static Install Find(string? ajiDir)
        {
            var conf = Path.Join(Path.GetTempPath(), $"videojanai-{Environment.ProcessId}.conf");
            if (!string.IsNullOrEmpty(ajiDir))
            {
                var dir = Path.GetFullPath(ajiDir);
                if (File.Exists(Path.Join(dir, Platform.Exe("aji_encode"))))
                {
                    // aji_encode's own folder (inference/, or a build folder); the models are next to it
                    var inference = dir.TrimEnd(Path.DirectorySeparatorChar, '/');
                    return new Install(Path.GetDirectoryName(inference)!, conf, inference);
                }
                else if (Directory.Exists(Path.Join(dir, "animejanai", "inference")))
                {
                    dir = Path.Join(dir, "animejanai");
                }
                return new Install(dir, conf);
            }
            var own = ExeDir;
            if (!IsSetUp(own) && GuiInstallDir is string gui && IsSetUp(gui))
            {
                return new Install(Path.Join(gui, "animejanai"), conf);
            }
            return new Install(Path.Join(own, "animejanai"), conf);
        }

        // The pack store while its folder is missing (the shared store moved to a drive that isn't
        // connected, or a folder this copy was set to with `VideoJaNaiUpdater --storage`), for a tree
        // that uses the store; else null. Nothing in the store loads meanwhile, so a run stops with
        // StoreMissingText instead of a missing-runtime error (or, on auto, DirectML).
        public async Task<StoreLocation.Info?> MissingStoreAsync() =>
            RuntimePacks.Read(Paths.InferenceDirectory) is null ? null
            : await MissingStoreAsync(Path.GetDirectoryName(AnimeJaNaiDirectory), ExeDir);

        // aji-runtime: at a tree's root, and next to videojanai (each reads the aji-runtime.conf beside it).
        public static async Task<StoreLocation.Info?> MissingStoreAsync(params string?[] folders) =>
            folders.OfType<string>().Select(StoreLocation.ExePath).FirstOrDefault(File.Exists) is string exe
                ? await StoreLocation.MissingAsync(exe)
                : null;

        // The shared store moved to a missing drive is reset with aji-runtime; any other store's folder
        // is replaced by choosing another place.
        public static string StoreMissingText(StoreLocation.Info store)
        {
            var text = StoreLocation.MissingText(store.Folder);
            var fix = store.Moved
                ? "reset the location: run `aji-runtime reset` (next to videojanai)"
                : "choose another place: run `VideoJaNaiUpdater --storage inside` (or `shared`, or a folder; next to videojanai)";
            return $"{char.ToLowerInvariant(text[0])}{text[1..]} Reconnect it, or {fix}, then `videojanai setup`";
        }

        public bool AjiEncodeExists => File.Exists(Paths.AjiEncodePath);
        public bool TensorRtInstalled => File.Exists(Paths.TrtexecPath);
        public bool TensorRtRtxInstalled => RuntimePacks.TensorRtRtxInstalled(Paths.InferenceDirectory);
        // libaji's built-in CUDA kernels (aji_cuda), which run without TensorRT on RTX 30 and newer
        public bool CudaNativeAvailable => RuntimePacks.CudaNativeInstalled(Paths.InferenceDirectory);
        // what CUDA has with this backend's engine fallback (TensorRT for Cuda, TensorRT-RTX for TensorRtRtx)
        public CudaSupport CudaFor(Backend backend) => RuntimePacks.Cuda(backend, TensorRtInstalled, TensorRtRtxInstalled, CudaNativeAvailable);
        // with either fallback, for choosing it
        public CudaSupport CudaAnyFallback => RuntimePacks.CudaAnyFallback(TensorRtInstalled, TensorRtRtxInstalled, CudaNativeAvailable);
        public bool DirectMlInstalled => File.Exists(Path.Join(Paths.InferenceDirectory, "aji_dml.dll"));

        public bool IsGuiInstall => GuiInstallDir is string gui &&
            Path.GetFullPath(Path.Join(gui, "animejanai")).Equals(Path.GetFullPath(AnimeJaNaiDirectory), StringComparison.OrdinalIgnoreCase);

        // `aji_encode --probe-encoders`, cached for a day per aji_encode build (it takes seconds);
        // fresh: always probe (devices). Null without an aji_encode that probes.
        public async Task<string?> ProbeAsync(bool fresh = false)
        {
            var cache = ProbeCachePath();
            if (!fresh && cache != null)
            {
                try
                {
                    var info = new FileInfo(cache);
                    if (info.Exists && DateTime.UtcNow - info.LastWriteTimeUtc < TimeSpan.FromDays(1))
                    {
                        var text = await File.ReadAllTextAsync(cache);
                        if (EncoderProbe.Parse(text) != null)
                        {
                            return text;
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            var output = await AjiProcess.ProbeAsync(Paths);
            if (output != null && cache != null)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                    await File.WriteAllTextAsync(cache, output);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return output;
        }

        private string? ProbeCachePath()
        {
            try
            {
                var exe = new FileInfo(Paths.AjiEncodePath);
                if (!exe.Exists)
                {
                    return null;
                }
                var key = $"{exe.FullName}|{exe.Length}|{exe.LastWriteTimeUtc.Ticks}";
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..16];
                var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
                return string.IsNullOrEmpty(root) ? null : Path.Join(root, "videojanai", $"probe-{hash}.txt");
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
