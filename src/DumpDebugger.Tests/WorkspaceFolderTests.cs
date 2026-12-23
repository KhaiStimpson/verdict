using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Rpc;
using DumpDebugger.Session;

namespace DumpDebugger.Tests;

/// <summary>Which folder a dump's pins are saved in, and that pins saved in any of them stay visible.</summary>
[SupportedOSPlatform("windows")]
public class WorkspaceFolderTests
{
    private static readonly DateTimeOffset Then = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);

    [Theory]
    [InlineData(".verdict")]
    [InlineData(".dumpdebugger")]
    public void Another_opening_at_the_same_moment_does_not_move_the_folder(string suffix)
    {
        using TempDirectory dir = new();
        string dump = NewDump(dir);
        string sidecar = Directory.CreateDirectory(dump + suffix).FullName;

        // What an earlier version, or another opening, holds while it tests the folder.
        using FileStream probe = File.Open(Path.Combine(sidecar, ".write-test"), FileMode.Create, FileAccess.Write, FileShare.None);

        Assert.Equal(sidecar, Workspace.For(dump).Directory);
    }

    [Fact]
    public void An_old_folder_that_cannot_be_written_is_not_replaced_by_a_new_one_beside_it()
    {
        using TempDirectory dir = new();
        string dump = NewDump(dir);
        string legacy = SavePins(dump + ".dumpdebugger", Saved("thread/1", "old"));
        using (new WriteDenied(legacy))
        {
            Workspace workspace = Workspace.For(dump);

            Assert.Equal(FallbackFor(dump), workspace.Directory);
            Assert.False(Directory.Exists(dump + ".verdict"));
            Assert.Equal(["thread/1"], PinStore.Read(workspace).Select(p => p.Uri));
        }

        Assert.Equal(legacy, Workspace.For(dump).Directory);
    }

    [Fact]
    public void Pins_in_a_folder_that_became_read_only_are_still_listed()
    {
        using TempDirectory dir = new();
        string dump = NewDump(dir);
        string beside = SavePins(dump + ".verdict", Saved("thread/1", "Ask Sam."));
        using WriteDenied denied = new(beside);

        Assert.Equal("Ask Sam.", Assert.Single(PinStore.Read(Workspace.For(dump))).Note);
    }

    [Fact]
    public void Pins_an_earlier_version_left_in_the_other_folders_are_listed()
    {
        using TempDirectory dir = new();
        string dump = NewDump(dir);
        SavePins(dump + ".verdict", Saved("thread/1"));
        SavePins(dump + ".dumpdebugger", Saved("thread/2"));
        SavePins(FallbackFor(dump), Saved("thread/3"));

        Assert.Equal(["thread/1", "thread/2", "thread/3"], PinStore.Read(Workspace.For(dump)).Select(p => p.Uri).Order());
    }

    [Fact]
    public void Edits_and_removals_stick_when_an_old_copy_is_in_a_folder_that_is_not_changed()
    {
        using TempDirectory dir = new();
        string dump = NewDump(dir);
        string beside = SavePins(dump + ".verdict", Saved("thread/1", "old note"), Saved("thread/2"), Saved("thread/3"));
        string before = File.ReadAllText(Path.Combine(beside, "pins.json"));
        using (new WriteDenied(beside))
        {
            Workspace fallback = Workspace.For(dump);
            // A clock behind the one that saved the pin must not make the edit look older.
            PinStore.Upsert(fallback, new PinUpsert("thread/1", EntityKind.Thread, "#1", ""), Then.AddDays(-1));
            PinStore.Remove(fallback, "thread/2");
            AssertPins(Workspace.For(dump));
        }

        Assert.Equal(before, File.ReadAllText(Path.Combine(beside, "pins.json")));

        // The share is writable again: its folder is used, with the edits made meanwhile.
        Workspace writable = Workspace.For(dump);
        Assert.Equal(beside, writable.Directory);
        AssertPins(writable);

        // And a pin that was removed can be pinned again.
        PinStore.Upsert(writable, new PinUpsert("thread/2", EntityKind.Thread, "#2", "again"), Then.AddDays(1));
        Assert.Equal("again", PinStore.Read(Workspace.For(dump)).Single(p => p.Uri == "thread/2").Note);

        static void AssertPins(Workspace workspace)
        {
            List<Pin> pins = PinStore.Read(workspace);
            Assert.Equal(["thread/1", "thread/3"], pins.Select(p => p.Uri).Order());
            Assert.All(pins, p => Assert.Equal("", p.Note));
        }
    }

    [Fact]
    public void Two_notes_on_one_pin_are_both_kept()
    {
        using TempDirectory dir = new();
        string dump = NewDump(dir);
        SavePins(dump + ".verdict", Saved("thread/1", "Ask Sam."));
        SavePins(FallbackFor(dump), Saved("thread/1", "Lock in foreach.", day: 1));
        Workspace workspace = Workspace.For(dump);

        PinStore.Upsert(workspace, new PinUpsert("thread/2", EntityKind.Thread, "#2", null), Then.AddDays(2)); // saves the joined list

        Assert.Equal("Lock in foreach.\n\nAsk Sam.", PinStore.Read(workspace).Single(p => p.Uri == "thread/1").Note);
    }

    [Fact]
    public void The_notice_names_the_folder_used_instead_and_pins_that_cannot_be_read()
    {
        using TempDirectory dir = new();
        string dump = NewDump(dir);
        string beside = SavePins(dump + ".verdict", Saved("thread/1"));
        Assert.Null(HostRpcServer.WorkspaceNotice(Workspace.For(dump)));

        string instead = $"Couldn't save to {beside}. The analysis, pins and notes for this dump are saved in {FallbackFor(dump)} instead.";
        using WriteDenied denied = new(beside);
        Workspace workspace = Workspace.For(dump);
        Assert.Equal(instead, HostRpcServer.WorkspaceNotice(workspace));

        string damaged = Path.Combine(Directory.CreateDirectory(dump + ".dumpdebugger").FullName, "pins.json");
        File.WriteAllText(damaged, "[{");
        Assert.Equal($"{instead} Couldn't read {damaged}, so the pins and notes in it aren't shown.", HostRpcServer.WorkspaceNotice(workspace));
        Assert.Equal(["thread/1"], PinStore.Read(workspace).Select(p => p.Uri));
    }

    [Fact]
    public void A_pins_file_that_cannot_be_read_right_now_is_not_replaced()
    {
        using TempDirectory dir = new();
        string dump = NewDump(dir);
        string pins = Path.Combine(SavePins(dump + ".verdict", Saved("thread/1")), "pins.json");
        Workspace workspace = Workspace.For(dump);
        using (File.Open(pins, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => PinStore.Upsert(workspace, new PinUpsert("thread/2", EntityKind.Thread, "#2", null), Then));
        }

        Assert.Equal(["thread/1"], PinStore.Read(workspace).Select(p => p.Uri));
    }

    private static string NewDump(TempDirectory dir)
    {
        string dump = Path.Combine(dir.Path, "w3wp.dmp");
        File.WriteAllText(dump, "not a real dump");
        return dump;
    }

    private static Pin Saved(string uri, string note = "", int day = 0) => new(uri, EntityKind.Thread, uri, note, Then, Then.AddDays(day));

    private static string SavePins(string folder, params Pin[] pins)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "pins.json"), JsonSerializer.Serialize(pins, ContractJson.Indented));
        return folder;
    }

    /// <summary>Spelled out here as 0.2.0 built it: pins saved there must still be found.</summary>
    private static string FallbackFor(string dump) => Path.Combine(AppPaths.DataRoot, "Workspaces",
        $"{Path.GetFileName(dump)}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dump.ToLowerInvariant())))[..16]}");

    /// <summary>A folder that can be read but not written, like one on a share that became read-only.</summary>
    private sealed class WriteDenied : IDisposable
    {
        private readonly DirectoryInfo _folder;
        private readonly FileSystemAccessRule _rule = new(WindowsIdentity.GetCurrent().User!, FileSystemRights.Write,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Deny);

        public WriteDenied(string folder)
        {
            _folder = new DirectoryInfo(folder);
            DirectorySecurity security = _folder.GetAccessControl();
            security.AddAccessRule(_rule);
            _folder.SetAccessControl(security);
        }

        public void Dispose()
        {
            DirectorySecurity security = _folder.GetAccessControl();
            security.RemoveAccessRuleSpecific(_rule);
            _folder.SetAccessControl(security);
        }
    }
}
