using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace VideoJaNai.Core
{
    // What a run reports while aji_encode works. Lines arrive on aji_encode's reader threads.
    public interface IEncodeObserver
    {
        // the command about to run, as the console shows it ("Upscaling with command: ...")
        void Command(string text);
        // an encode is starting: progress starts over
        void EncodeStarting(string input, string output);
        void Stdout(string line);
        void Stderr(string line);
        void Started(Process process) { }
    }

    // One run of a job over inputs, as the GUI and the command line both do it: the conf is written
    // once (Prepare), then each video is encoded by one aji_encode. aji_encode prepares the engines
    // before the first frame (TensorRT builds one on first use for a model and size, which can take
    // minutes, and loads it from its cache after that), reporting it as PROGRESS phase=build_engine
    // lines (pct=0, then pct=100) ahead of the encode's own. Damaged spots in the source come as
    // DAMAGE lines (see DamageSpot), collected into the result, as is the held-frame reuse it
    // reports at the end (see HeldFrameReuse).
    public sealed class EncodeRunner(AjiPaths paths)
    {
        public AjiPaths Paths { get; } = paths;

        public void Prepare(EncodeJob job) => AjiConf.Write(job, Paths);

        public async Task<int> EncodeAsync(EncodeJob job, string input, string output, IEncodeObserver observer,
                                           string? previewPath = null, CancellationToken ct = default)
        {
            var args = AjiArgs.Build(job, Paths, input, output, AjiMode.Encode, previewPath);
            observer.Command($"Upscaling with command: {Paths.AjiEncodePath} {args}");
            observer.EncodeStarting(input, output);
            return await Run(args, observer, ct);
        }

        // EncodeAsync into the output's partial file, which becomes the output only when the encode
        // succeeds (see PartialOutput).
        public async Task<EncodeResult> EncodeToOutputAsync(EncodeJob job, string input, string output, IEncodeObserver observer,
                                                            string? previewPath = null, CancellationToken ct = default)
        {
            var watch = new RunWatch(observer);
            var result = await PartialOutput.WriteAsync(output, temp => EncodeAsync(job, input, temp, watch, previewPath, ct));
            if (!result.Written)
            {
                result = result with { EngineFailed = watch.Progress.PreparingEngine && watch.Progress.Percent < 100 };
            }
            var damage = watch.Damage;
            if (damage.Count > 0)
            {
                // --on-damage fail: aji_encode stopped at the (first) damaged place
                result = result with
                {
                    Damage = damage,
                    StoppedOnDamage = !job.ContinueOnDamage && !result.Written && result.ExitCode != 0 && !result.EngineFailed,
                };
            }
            if (!result.Written && watch.ReadError is string readError)
            {
                result = result with { ReadError = readError };
            }
            if (!result.Written && watch.NativeModelUnsupported)
            {
                result = result with { NativeModelUnsupported = true };
            }
            if (result.Written && watch.HeldFrames is HeldFrameReuse held)
            {
                result = result with { HeldFrames = held };
            }
            return result;
        }

        private Task<int> Run(string args, IEncodeObserver observer, CancellationToken ct) =>
            AjiProcess.RunAsync(Paths, args, observer.Stdout, observer.Stderr, observer.Started, ct);

        // The observer, with its own read of the output lines: whether aji_encode stopped while it
        // was still preparing the engines, the damaged places it reported, a failed read of the
        // input ("reading the input failed after 0:09.5: I/O error", which fails in both modes) and
        // the held-frame reuse it reported.
        private sealed class RunWatch(IEncodeObserver inner) : IEncodeObserver
        {
            private const string ReadFailed = "reading the input failed";
            private readonly List<DamageSpot> _damage = [];
            private string? _readError;
            private HeldFrameReuse? _heldFrames;
            private bool _nativeModelUnsupported;

            public AjiProgress Progress { get; } = new();

            public IReadOnlyList<DamageSpot> Damage
            {
                get
                {
                    lock (_damage)
                    {
                        return [.. _damage];
                    }
                }
            }

            public void Command(string text) => inner.Command(text);
            public void EncodeStarting(string input, string output) => inner.EncodeStarting(input, output);
            public string? ReadError
            {
                get
                {
                    lock (_damage)
                    {
                        return _readError;
                    }
                }
            }

            public HeldFrameReuse? HeldFrames
            {
                get
                {
                    lock (_damage)
                    {
                        return _heldFrames;
                    }
                }
            }

            public bool NativeModelUnsupported
            {
                get
                {
                    lock (_damage)
                    {
                        return _nativeModelUnsupported;
                    }
                }
            }

            public void Started(Process process) => inner.Started(process);

            public void Stderr(string line)
            {
                if (line.StartsWith(ReadFailed, StringComparison.Ordinal))
                {
                    lock (_damage)
                    {
                        _readError ??= line.TrimEnd('.');
                    }
                }
                else if (HeldFrameReuse.Parse(line) is HeldFrameReuse held)
                {
                    lock (_damage)
                    {
                        _heldFrames = held;
                    }
                }
                else if (NativeKernelErrors.IsUnsupportedModel(line))
                {
                    lock (_damage)
                    {
                        _nativeModelUnsupported = true;
                    }
                }
                inner.Stderr(line);
            }

            public void Stdout(string line)
            {
                Progress.Handle(line);
                if (DamageSpot.Parse(line) is DamageSpot spot)
                {
                    lock (_damage)
                    {
                        _damage.Add(spot);
                    }
                }
                inner.Stdout(line);
            }
        }
    }

    // An encode's exit code, whether its output was written, whether aji_encode stopped while
    // preparing the engines (a failed TensorRT engine build, say), the damaged places it reported
    // in the source (StoppedOnDamage: it stopped at one, --on-damage fail), its message when it
    // failed reading the input, and, for a written video, its held-frame reuse when it reported one.
    public readonly record struct EncodeResult(int ExitCode, bool Written, bool EngineFailed = false)
    {
        private readonly IReadOnlyList<DamageSpot>? _damage;

        public IReadOnlyList<DamageSpot> Damage
        {
            get => _damage ?? [];
            init => _damage = value;
        }

        public bool StoppedOnDamage { get; init; }

        // "reading the input failed after 0:09.5: I/O error"
        public string? ReadError { get; init; }

        // "held frames: reused 1055 of 3412 (30.9%)"; null when aji_encode didn't reuse frames (off,
        // or not for this chain: its log says why)
        public HeldFrameReuse? HeldFrames { get; init; }

        // why the output wasn't written
        public string Failure => ExitCode == 0 ? "aji_encode wrote no output"
                               : EngineFailed ? $"the engine could not be prepared (exit code {ExitCode})"
                               : StoppedOnDamage ? $"damaged video at {Damage[0].Where}"
                               : ReadError is string readError ? readError
                               : $"aji_encode failed (exit code {ExitCode})";

        // aji_encode reported a model the built-in CUDA kernels can't run, with no TensorRT to fall
        // back to (NativeKernelErrors): the front ends add CudaSupport.NativeOnlyHint to the failure.
        public bool NativeModelUnsupported { get; init; }

        // "Finished with damage in 3 places (12:34, 12:35, 41:02)" for a written video with damage
        // (--on-damage continue), else null
        public string? FinishedWithDamage => Written && Damage.Count > 0 ? DamageText.Finished(Damage) : null;
    }

    // libaji's error for a model its built-in CUDA kernels can't run where there is no TensorRT to fall
    // back to (aji_cuda: "... the native kernels can't run this model ... has no TensorRT ..."), as
    // opposed to any other failure (an encoder error, a full disk).
    public static class NativeKernelErrors
    {
        public static bool IsUnsupportedModel(string line) =>
            line.Contains("the native kernels can't run this model", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("has no TensorRT", StringComparison.Ordinal);
    }

    // An encode writes a temporary file next to its output, which becomes the output only when
    // aji_encode exits 0 having written it, so a stopped or failed encode never leaves a half-written
    // file (which skip-existing would then keep) and never replaces an output that was there.
    public static class PartialOutput
    {
        // ep01-animejanai.mkv -> ep01-animejanai.videojanai-partial.mkv (the extension still picks
        // the container)
        public static string PathFor(string output) =>
            Path.Join(Path.GetDirectoryName(output), Path.GetFileNameWithoutExtension(output) + BatchPlanning.PartialMarker + Path.GetExtension(output));

        // write(the partial path) -> its exit code; the partial file is moved to output on success
        // and deleted otherwise (also when write throws, cancelled included). Moving it can throw
        // (the output open elsewhere, say).
        public static async Task<EncodeResult> WriteAsync(string output, Func<string, Task<int>> write)
        {
            var temp = PathFor(output);
            try
            {
                var rc = await write(temp);
                if (rc == 0 && File.Exists(temp))
                {
                    File.Move(temp, output, overwrite: true);
                    return new EncodeResult(rc, true);
                }
                return new EncodeResult(rc, false);
            }
            finally
            {
                TryDelete(temp);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception)
            {
                // a leftover temporary file is harmless
            }
        }
    }
}
