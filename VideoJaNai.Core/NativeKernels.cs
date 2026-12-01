using System;
using System.Collections.Generic;
using System.Linq;

namespace VideoJaNai.Core
{
    // One model step's native-kernel outcome, as aji_encode logs it with its numbered chain steps on
    // stderr (TensorRT backends with native on, libaji's default). Newer libaji puts it on an indented,
    // unnumbered line under the step it belongs to:
    //   "3. Applied Model: <model>;    New Video Resolution: 3840x2160"
    //   "   native kernels: <what>"
    //   "   TensorRT (native kernels not used: <why>)"                     (or TensorRT-RTX)
    // libaji 0.33.0 and older logged it as a step of its own, before the model's:
    //   "3. Native kernels: <model> (<what>)"
    //   "3. Native kernels not used for <model>: <why>; using TensorRT"
    // RIFE and TemporalFix log the same way. With native=off, and on DirectML, there are no such lines.
    // Message is the old one-line form either way ("Native kernels: <model> (<what>)", "Native kernels
    // not used for <model>: <why>; using TensorRT"); Detail is <what> for a native model and <why> for
    // one that isn't.
    public sealed record NativeKernelStep(string Model, bool Used, string Detail, string Message);

    public static class NativeKernels
    {
        private const string UsedPrefix = "Native kernels: ";
        private const string NotUsedPrefix = "Native kernels not used for ";

        // The step a line in libaji 0.33.0's form reports, else null.
        public static NativeKernelStep? FromAjiLog(string line)
        {
            var text = WithoutStepNumber(line.Trim());
            if (text.StartsWith(UsedPrefix, StringComparison.Ordinal))
            {
                var rest = text[UsedPrefix.Length..];
                var open = rest.IndexOf(" (", StringComparison.Ordinal);
                if (open <= 0 || !rest.EndsWith(')'))
                {
                    return null;
                }
                return new NativeKernelStep(rest[..open], true, rest[(open + 2)..^1], text);
            }
            if (text.StartsWith(NotUsedPrefix, StringComparison.Ordinal))
            {
                var rest = text[NotUsedPrefix.Length..];
                var colon = rest.IndexOf(": ", StringComparison.Ordinal);
                if (colon <= 0)
                {
                    return null;
                }
                var why = rest[(colon + 2)..];
                var tail = why.LastIndexOf("; using ", StringComparison.Ordinal);
                if (tail >= 0)
                {
                    why = why[..tail];
                }
                return new NativeKernelStep(rest[..colon], false, why, text);
            }
            return null;
        }

        // "12. text" -> "text"; anything else as is.
        internal static string WithoutStepNumber(string line)
        {
            var i = 0;
            while (i < line.Length && char.IsAsciiDigit(line[i]))
            {
                i++;
            }
            return i > 0 && i + 1 < line.Length && line[i] == '.' && line[i + 1] == ' ' ? line[(i + 2)..] : line;
        }
    }

    // Reads aji_encode's stderr line by line, in order, and returns each model's native-kernel outcome
    // in either form. A detail line belongs to the numbered step just before it, which names the model.
    public sealed class NativeKernelLog
    {
        private const string Detail = "   ";
        private const string UsedPrefix = "native kernels: ";
        private const string NotUsedInfix = " (native kernels not used: ";

        private string? _model;  // the model of the step on the line before, if that was a model step

        public NativeKernelStep? Read(string line)
        {
            if (!line.StartsWith(Detail, StringComparison.Ordinal))
            {
                var text = line.Trim();
                var step = NativeKernels.WithoutStepNumber(text);
                _model = step.Length != text.Length ? ModelOf(step) : null;
                return NativeKernels.FromAjiLog(line);
            }
            if (_model is not string model)
            {
                return null;
            }
            var detail = line.Trim();
            if (detail.StartsWith(UsedPrefix, StringComparison.Ordinal))
            {
                var what = detail[UsedPrefix.Length..];
                return new NativeKernelStep(model, true, what, $"Native kernels: {model} ({what})");
            }
            var at = detail.IndexOf(NotUsedInfix, StringComparison.Ordinal);
            if (at > 0 && detail.EndsWith(')'))
            {
                var backend = detail[..at];
                var why = detail[(at + NotUsedInfix.Length)..^1];
                return new NativeKernelStep(model, false, why, $"Native kernels not used for {model}: {why}; using {backend}");
            }
            return null;
        }

        public void Reset() => _model = null;

        // The model a numbered step runs, else null:
        //   "Applied Model: <model>;    New Video Resolution: ..."
        //   "Applied Temporal Model: <model> (7 frames);    New Video Resolution: ..."
        //   "Applied RIFE v422 Interpolation 2.000x;    New Video FPS: ..." (or "Padded to ..., applied RIFE v422 ...")
        //   "Building TensorRT engine for <model> for 1920x1080 (first play at this resolution)"
        private static string? ModelOf(string step)
        {
            if (After(step, "Applied Model: ") is string m)
            {
                return Before(m, ";");
            }
            if (After(step, "Applied Temporal Model: ") is string t)
            {
                return Before(t, " (");
            }
            if (step.Contains("RIFE v", StringComparison.Ordinal) && step.Contains(" Interpolation ", StringComparison.Ordinal))
            {
                var code = step[(step.IndexOf("RIFE v", StringComparison.Ordinal) + 6)..];
                return RifeModel(code[..code.TakeWhile(char.IsAsciiDigit).Count()]);
            }
            if ((step.StartsWith("Building ", StringComparison.Ordinal) || step.StartsWith("Preparing ", StringComparison.Ordinal)) &&
                After(step, " engine for ") is string e)
            {
                return Before(e, " for ");
            }
            return null;
        }

        // libaji's RIFE file name for a model code (aji_rife_model_name): 422 -> rife_v4.22,
        // 4221 -> rife_v4.22_lite, 4262 -> rife_v4.26_heavy.
        private static string? RifeModel(string code)
        {
            if (code == "4262")
            {
                return "rife_v4.26_heavy";
            }
            if (code.Length < 2)
            {
                return null;
            }
            var name = $"rife_v{code[0]}.{code[1..Math.Min(3, code.Length)]}";
            return code.Length == 4 && code[^1] == '1' ? name + "_lite" : name;
        }

        private static string? After(string s, string prefix)
        {
            var i = s.IndexOf(prefix, StringComparison.Ordinal);
            return i < 0 ? null : s[(i + prefix.Length)..];
        }

        private static string Before(string s, string end)
        {
            var i = s.IndexOf(end, StringComparison.Ordinal);
            return i < 0 ? s : s[..i];
        }
    }

    // The native-kernel outcome of a run (one video, or a batch: a model counts as native only if it
    // was on every video it ran on; the first reason it wasn't is kept). Models in chain order, once each.
    public sealed class NativeKernelSummary
    {
        private readonly List<NativeKernelStep> _models = [];
        private readonly NativeKernelLog _log = new();

        public IReadOnlyList<NativeKernelStep> Models => _models;
        public int Total => _models.Count;
        public int UsedCount => _models.Count(m => m.Used);
        public bool AllUsed => Total > 0 && UsedCount == Total;
        public NativeKernelStep? FirstNotUsed => _models.FirstOrDefault(m => !m.Used);

        public void Clear()
        {
            _models.Clear();
            _log.Reset();
        }

        // Reads the next stderr line (in order: a detail line needs the step before it). Returns the step
        // when it changed the summary, else null.
        public NativeKernelStep? Add(string line) => _log.Read(line) is NativeKernelStep step ? Add(step) : null;

        // Adds a model's outcome. Returns it when it changed the summary (a model seen for the first time,
        // or one that was native until now and isn't on this video), else null.
        public NativeKernelStep? Add(NativeKernelStep step)
        {
            var at = _models.FindIndex(m => m.Model == step.Model);
            if (at < 0)
            {
                _models.Add(step);
                return step;
            }
            if (_models[at].Used && !step.Used)
            {
                _models[at] = step;
                return step;
            }
            return null;
        }
    }
}
