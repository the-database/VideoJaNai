using AnimeJaNaiConverterGui.Services;
using Avalonia.Collections;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VideoJaNai.Tests
{
    class FakePythonService : IPythonService
    {
        // Whether the trt-rtx and TensorRT components are installed, and TensorRT was turned down,
        // per test (the fake is one shared instance and test classes run in parallel): both installed
        // unless a test scopes them out with WithoutTensorRtRtx / WithoutTensorRt.
        static readonly AsyncLocal<bool?> _tensorRtRtxInstalled = new();
        static readonly AsyncLocal<bool?> _tensorRtInstalled = new();
        static readonly AsyncLocal<bool?> _tensorRtDeclined = new();

        public static IDisposable WithoutTensorRtRtx()
        {
            _tensorRtRtxInstalled.Value = false;
            return new Restore();
        }

        // no TensorRT engines at all (neither component): CUDA has its built-in kernels alone;
        // declined: the user turned TensorRT down in setup
        public static IDisposable WithoutTensorRt(bool declined = false)
        {
            _tensorRtRtxInstalled.Value = false;
            _tensorRtInstalled.Value = false;
            _tensorRtDeclined.Value = declined;
            return new Restore();
        }

        // TensorRT-RTX installed without TensorRT (an install that took trt-rtx alone)
        public static IDisposable WithTensorRtRtxOnly()
        {
            _tensorRtRtxInstalled.Value = true;
            _tensorRtInstalled.Value = false;
            return new Restore();
        }

        sealed class Restore : IDisposable
        {
            public void Dispose()
            {
                _tensorRtRtxInstalled.Value = null;
                _tensorRtInstalled.Value = null;
                _tensorRtDeclined.Value = null;
            }
        }

        public bool IsInferenceInstalled() => true;
        public bool IsTensorRtInstalled() => _tensorRtInstalled.Value ?? true;
        public bool IsTensorRtRtxInstalled() => _tensorRtRtxInstalled.Value ?? true;
        public bool IsCudaNativeAvailable() => true;
        public bool IsTensorRtDeclined() => _tensorRtDeclined.Value ?? false;
        public bool AreModelsInstalled() => true;
        public bool IsFfmpegInstalled() => true;
        public string ModelsDirectory => "";
        public string BackendDirectory => "";
        public string FfmpegDirectory => "";
        public string FfmpegPath => "";
        public string AnimeJaNaiDirectory => "";
        public string InferenceDirectory => "";
        public string RifeModelsDirectory => "";
        public string AjiEncodePath => "";
        public string TrtexecPath => "";
        public string ConfPath => "";
        public void ExtractZip(string archivePath, string outFolder, ProgressChanged progressChanged) { }
        public AvaloniaList<string> AllModels { get; } = [];
    }

    class FakeUpdateManagerService : IUpdateManagerService
    {
        public bool IsInstalled => false;
        public string AppVersion => "0.0.0";
        public string InstallDir => "";
        public string UpdaterPath => "";
        public Task<string?> CheckForUpdateAsync() => Task.FromResult<string?>(null);
        public void ApplyUpdateAndRestart() { }
        public Task<string?> DownloadUpdateAsync(Action<string>? onLine, CancellationToken ct) => Task.FromResult<string?>(null);
        public void ApplyUpdateOnExit() { }
        public string? TakeLastUpdateError() => null;
        public Task<string> GetComponentsJsonAsync(string extraArguments = "") => Task.FromResult("[]");
        public Task<int> RunUpdaterStreamingAsync(string arguments, Action<string>? onLine, CancellationToken ct = default) => Task.FromResult(0);
        public Task<(int ExitCode, string Output)> RunUpdaterAsync(IReadOnlyList<string> arguments, Action<string>? onLine = null, CancellationToken ct = default) =>
            Task.FromResult((-1, ""));
    }
}
