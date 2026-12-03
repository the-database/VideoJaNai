using System.Collections.Generic;
using System.IO;
using System.Linq;
using VideoJaNai.Core;
using Xunit;

namespace VideoJaNai.Core.Tests
{
    // The updater's TensorRT choice and components.json (VideoJaNaiUpdater compiles these in): the
    // "tensorrt" alias for --include / --exclude, the declined mark and when it changes, and a file
    // with only the mark, which records no packs.
    public class ComponentChoicesTests
    {
        static readonly string[] Published = ["trt-runtime", "trt-sm86", "trt-sm120", "trt-ptx", "trt-rtx", "rife"];
        static readonly string[] Rec = ["trt-runtime", "trt-sm86", "trt-rtx"];
        static readonly string[] Declined = ["tensorrt"];

        static Dictionary<string, string> Installed(params string[] packs) => packs.ToDictionary(p => p, _ => "1");

        static (HashSet<string> Include, HashSet<string> Exclude) Choices(string[] include, string[] exclude,
                                                                         Dictionary<string, string> installed, string[] declined) =>
            TensorRtChoice.AutoChoices(include, exclude, Published, Rec, installed, declined);

        [Fact]
        public void IncludeTensorRtTakesThePacksThisHardwareNeeds()
        {
            var (include, exclude) = Choices(["tensorrt", "rife"], [], Installed(), []);
            Assert.Equal(["rife", "trt-rtx", "trt-runtime", "trt-sm86"], include.Order());
            Assert.Empty(exclude);
            // an included pack wins over a decline
            (include, exclude) = Choices(["trt-sm86"], [], Installed(), Declined);
            Assert.Contains("trt-sm86", include);
            Assert.DoesNotContain("trt-sm86", exclude);
        }

        [Fact]
        public void ExcludeTensorRtLeavesOutEveryTensorRtPackEvenInstalledOnes()
        {
            var (include, exclude) = Choices([], ["tensorrt"], Installed("trt-runtime", "trt-sm86", "rife"), []);
            Assert.Equal(["trt-ptx", "trt-rtx", "trt-runtime", "trt-sm120", "trt-sm86"], exclude.Order());
            Assert.Empty(include);
            (_, exclude) = Choices([], ["tensorrt", "rife"], Installed(), []);
            Assert.Contains("rife", exclude);
            Assert.DoesNotContain("tensorrt", exclude);
        }

        [Fact]
        public void DeclinedLeavesOutTheTensorRtPacksNotInstalled()
        {
            // trt-rtx installed (an install that had it before), the runtime not: only the rest
            var (_, exclude) = Choices([], [], Installed("trt-rtx", "rife"), Declined);
            Assert.Equal(["trt-ptx", "trt-runtime", "trt-sm120", "trt-sm86"], exclude.Order());
            // once the runtime is installed the mark doesn't count: its packs stay current
            (_, exclude) = Choices([], [], Installed("trt-runtime"), Declined);
            Assert.Empty(exclude);
            Assert.False(TensorRtChoice.Declined(Declined, Installed("trt-runtime")));
            Assert.True(TensorRtChoice.Declined(["TensorRT"], Installed("rife")));
            Assert.False(TensorRtChoice.Declined([], Installed()));
        }

        // What --auto installs: the packs it preselects or is asked for, minus what it leaves out.
        static List<string> AutoInstalls(string[] include, string[] exclude, Dictionary<string, string> installed,
                                         string[] declined, bool offByDefault)
        {
            var (inc, exc) = TensorRtChoice.AutoChoices(include, exclude, Published, Rec, installed, declined, offByDefault);
            return Published.Where(p => (TensorRtChoice.Preselect(p, installed, Rec, declined, offByDefault) || inc.Contains(p)) &&
                                        !exc.Contains(p)).Order().ToList();
        }

        // RTX 30 and newer (the built-in CUDA kernels run every default model): TensorRT is off by
        // default, so a fresh --auto installs none of it; RTX 20 / GTX 16 series alone: it's on.
        [Fact]
        public void TensorRtIsOffByDefaultWhereTheBuiltInKernelsRun()
        {
            Assert.Empty(AutoInstalls([], [], Installed(), [], offByDefault: true));
            Assert.Equal(["trt-rtx", "trt-runtime", "trt-sm86"], AutoInstalls([], [], Installed(), [], offByDefault: false));
            Assert.True(TensorRtChoice.Off([], Installed(), offByDefault: true));
            Assert.False(TensorRtChoice.Off([], Installed(), offByDefault: false));
            Assert.False(TensorRtChoice.Preselect("trt-runtime", Installed(), Rec, [], offByDefault: true));
            Assert.True(TensorRtChoice.Preselect("trt-runtime", Installed(), Rec, [], offByDefault: false));
            // a decline still holds where TensorRT is on by default
            Assert.Empty(AutoInstalls([], [], Installed(), Declined, offByDefault: false));
        }

        // An install that has TensorRT keeps it and keeps it current, off by default or not: a new
        // GPU generation's builder pack comes too.
        [Fact]
        public void AnInstalledTensorRtStaysCurrentWhereItsOffByDefault()
        {
            var installed = Installed("trt-runtime", "trt-sm120");
            Assert.False(TensorRtChoice.Off([], installed, offByDefault: true));
            Assert.Equal(["trt-rtx", "trt-runtime", "trt-sm120", "trt-sm86"], AutoInstalls([], [], installed, [], offByDefault: true));
            // TensorRT-RTX alone (installed from App Settings) stays, and brings no TensorRT
            Assert.Equal(["trt-rtx"], AutoInstalls([], [], Installed("trt-rtx"), [], offByDefault: true));
        }

        // Asked for (--include tensorrt: the installer's box, setup --tensorrt, App Settings), it
        // installs where it's off by default, and a decline doesn't stop that.
        [Fact]
        public void IncludeTensorRtInstallsItWhereItsOffByDefault()
        {
            Assert.Equal(["trt-rtx", "trt-runtime", "trt-sm86"], AutoInstalls(["tensorrt"], [], Installed(), [], offByDefault: true));
            Assert.Equal(["trt-rtx", "trt-runtime", "trt-sm86"], AutoInstalls(["tensorrt"], [], Installed(), Declined, offByDefault: true));
            Assert.Empty(AutoInstalls([], ["tensorrt"], Installed(), [], offByDefault: false));
        }

        [Fact]
        public void WhatChangesTheMark()
        {
            Assert.True(TensorRtChoice.AutoChange([], ["tensorrt"], tensorRtRequired: false));
            Assert.False(TensorRtChoice.AutoChange(["tensorrt"], [], false));
            Assert.False(TensorRtChoice.AutoChange(["trt-sm86"], [], false));
            Assert.Null(TensorRtChoice.AutoChange(["rife"], ["rife"], false));
            Assert.True(TensorRtChoice.DeclineChange(false));
            Assert.False(TensorRtChoice.InstallChange("trt-ptx"));
            Assert.Null(TensorRtChoice.InstallChange("rife"));
            Assert.True(TensorRtChoice.RemoveChange("trt-runtime", false));
            Assert.Null(TensorRtChoice.RemoveChange("trt-sm86", false));
            Assert.Equal(5, Published.Count(TensorRtChoice.Group));
            Assert.False(TensorRtChoice.Group("rife"));
        }

        // Where CUDA needs TensorRT (Linux, for now) nothing declines it; taking a mark back still works.
        [Fact]
        public void NothingDeclinesTensorRtWhereCudaNeedsIt()
        {
            Assert.Null(TensorRtChoice.AutoChange([], ["tensorrt"], tensorRtRequired: true));
            Assert.Null(TensorRtChoice.DeclineChange(true));
            Assert.Null(TensorRtChoice.RemoveChange("trt-runtime", true));
            Assert.False(TensorRtChoice.AutoChange(["tensorrt"], [], true));
        }

        [Fact]
        public void TheFileReadsBack()
        {
            var text = ComponentsFile.Write(Installed("rife", "trt-runtime"), ["tensorrt"]);
            Assert.Equal(["rife", "trt-runtime"], ComponentsFile.ReadInstalled(text)!.Keys.Order());
            Assert.Equal(["tensorrt"], ComponentsFile.ReadDeclined(text));
            // a file from before the mark
            Assert.Empty(ComponentsFile.ReadDeclined("""{"installed":{"rife":"1"}}"""));
            Assert.Equal(["rife"], ComponentsFile.ReadInstalled("""{"installed":{"rife":"1"}}""")!.Keys);
            Assert.Null(ComponentsFile.ReadInstalled(null));
            Assert.Null(ComponentsFile.ReadInstalled("not json"));
            Assert.Empty(ComponentsFile.ReadDeclined("not json"));
        }

        // A decline on a tree without components.json (the installer's, before any setup) writes the
        // mark alone, at once: no "installed", so the packs are still inferred from disk, the setup
        // still counts as not run (the first --auto runs as before), and the mark survives a failed
        // download.
        [Fact]
        public void ADeclineAloneRecordsNoPacks()
        {
            var text = ComponentsFile.WithTensorRtChange(null, true)!;
            Assert.Null(ComponentsFile.ReadInstalled(text));
            Assert.Contains("tensorrt", ComponentsFile.ReadDeclined(text));
            Assert.DoesNotContain("installed", text);

            using var t = new TempDir();
            Assert.False(ComponentsFile.SetupRan(t.Path));
            Assert.False(ComponentsFile.TensorRtDeclined(t.Path));
            File.WriteAllText(ComponentsFile.PathIn(t.Path), text);
            Assert.False(ComponentsFile.SetupRan(t.Path));
            Assert.True(ComponentsFile.TensorRtDeclined(t.Path));
            Assert.True(RuntimePacks.TensorRtDeclined(t.Path));
            File.WriteAllText(ComponentsFile.PathIn(t.Path), ComponentsFile.Write(new Dictionary<string, string>(), []));
            Assert.True(ComponentsFile.SetupRan(t.Path));

            // nothing to write: no change, or taking back a mark that isn't there
            Assert.Null(ComponentsFile.WithTensorRtChange(null, false));
            Assert.Null(ComponentsFile.WithTensorRtChange(null, null));
        }

        [Fact]
        public void AChangeKeepsWhatIsInstalled()
        {
            var managed = ComponentsFile.Write(Installed("rife"), []);
            var declined = ComponentsFile.WithTensorRtChange(managed, true)!;
            Assert.Equal(["rife"], ComponentsFile.ReadInstalled(declined)!.Keys);
            Assert.Contains("tensorrt", ComponentsFile.ReadDeclined(declined));
            var back = ComponentsFile.WithTensorRtChange(declined, false)!;
            Assert.Equal(["rife"], ComponentsFile.ReadInstalled(back)!.Keys);
            Assert.Empty(ComponentsFile.ReadDeclined(back));
            // a mark alone taken back stays without "installed"
            Assert.Null(ComponentsFile.ReadInstalled(ComponentsFile.WithTensorRtChange(ComponentsFile.WithTensorRtChange(null, true), false)));
        }
    }
}
