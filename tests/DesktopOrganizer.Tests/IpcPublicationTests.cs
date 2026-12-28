using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using DesktopOrganizer.Infrastructure.Interop;
using State = DesktopOrganizer.Infrastructure.Interop.ShellHookBridge.ShellHookSharedState;

namespace DesktopOrganizer.Tests;

public sealed class IpcPublicationTests
{
    [Fact]
    public async Task SeparateProcessesNeverReadMixedSlots()
    {
        const string key = "DO_TEST_IPC_READER";
        var token = Environment.GetEnvironmentVariable(key);
        var id = token is null ? Guid.NewGuid() : Guid.ParseExact(token, "N");
        var name = $@"Local\DesktopOrganizer.Tests.{id:N}";
        using var map = token is null ? MemoryMappedFile.CreateNew(name, ShellHookBridge.SharedStateByteSize)
            : MemoryMappedFile.OpenExisting(name);
        using var view = map.CreateViewAccessor();
        if (token is not null) { Exercise(view, reader: true); return; }

        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(typeof(IpcPublicationTests).Assembly.Location);
        start.ArgumentList.Add("-method");
        start.ArgumentList.Add($"{typeof(IpcPublicationTests).FullName}.{nameof(SeparateProcessesNeverReadMixedSlots)}");
        start.Environment[key] = id.ToString("N");
        using var child = Process.Start(start)!;
        Exercise(view, reader: false);
        await child.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(0, child.ExitCode);
        Assert.True(view.ReadUInt32(56) > 0);
    }

    private static unsafe void Exercise(MemoryMappedViewAccessor view, bool reader)
    {
        byte* ptr = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
        try
        {
            ref var state = ref *(State*)ptr;
            var timer = Stopwatch.StartNew();
            if (reader)
            {
                Interlocked.Exchange(ref state.Attached, 1);
                while (Volatile.Read(ref state.Active) == 0 && timer.Elapsed.TotalSeconds < 20)
                {
                    uint stamp = Volatile.Read(ref state.Published);
                    if (stamp == 0) continue;
                    int slot = (int)(stamp & 3);
                    Interlocked.Exchange(ref state.Reading, (uint)slot);
                    if (Volatile.Read(ref state.Published) == stamp)
                    {
                        var snapshot = state.Slots[slot];
                        if (snapshot.Fences[0].Left != snapshot.Fences[63].Right ||
                            snapshot.ItemRules[2047] != (snapshot.Fences[0].Left & 1))
                            Assert.Fail("Mixed publication");
                        state.CustomDrawPrePaint++;
                    }
                    Interlocked.Exchange(ref state.Reading, uint.MaxValue);
                }
                Assert.Equal(1u, Volatile.Read(ref state.Active));
            }
            else
            {
                while (Volatile.Read(ref state.Attached) == 0 && timer.Elapsed.TotalSeconds < 20) Thread.Sleep(1);
                Assert.Equal(1u, Volatile.Read(ref state.Attached));
                uint publication = uint.MaxValue - 9;
                var snapshot = new ShellHookBridge.Snapshot { FenceCount = 64, ItemRuleCount = 2048 };
                for (int i = 1; i <= 1_000_000; i++)
                {
                    snapshot.Fences[0].Left = snapshot.Fences[63].Right = i;
                    snapshot.ItemRules[2047] = (byte)(i & 1);
                    ShellHookBridge.Publish(ref state, ref publication, in snapshot);
                }
                Interlocked.Exchange(ref state.Active, 1);
            }
        }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }
}
