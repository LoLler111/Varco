using Varco.Unix;
using Varco.Unix.Linux;

namespace Varco.Tests;

/// <summary>Le parti dell'agent di Linux e macOS che non hanno bisogno di un desktop vero.</summary>
public class UnixTests
{
    /// <summary>Un monitor finto che risponde come uno vero: ricorda l'ultimo pacchetto e restituisce una risposta pronta.</summary>
    private sealed class FakeMonitor : IDdcMonitor
    {
        public List<byte[]> Written = [];
        public byte[] Reply = [];
        public string Name => "finto";
        public bool Write(ReadOnlySpan<byte> payload) { Written.Add(payload.ToArray()); return true; }
        public bool Read(Span<byte> reply) { Reply.AsSpan(0, reply.Length).CopyTo(reply); return true; }
        public void Dispose() { }
    }

    [Fact]
    public void Ddc_set_vcp_packet_has_the_mccs_checksum()
    {
        var m = new FakeMonitor();
        Assert.True(DdcCi.SetVcp(m, 0xD6, 4));
        // 0x6E ^ 0x51 ^ 0x84 ^ 0x03 ^ 0xD6 ^ 0x00 ^ 0x04 (esempio dalla specifica DDC/CI, come ddcutil setvcp d6 4)
        Assert.Equal(new byte[] { 0x84, 0x03, 0xD6, 0x00, 0x04, 0x6E ^ 0x51 ^ 0x84 ^ 0x03 ^ 0xD6 ^ 0x04 }, m.Written[0]);
    }

    [Fact]
    public void Ddc_get_vcp_reads_the_current_value_and_rejects_bad_replies()
    {
        byte[] Reply(byte code, ushort current, bool goodChecksum = true)
        {
            var r = new byte[] { 0x6E, 0x88, 0x02, 0x00, code, 0x00, 0x00, 0x05, (byte)(current >> 8), (byte)current, 0 };
            r[10] = (byte)(DdcCi.Checksum(0x50, r.AsSpan(0, 10)) ^ (goodChecksum ? 0 : 0xFF));
            return r;
        }
        var m = new FakeMonitor { Reply = Reply(0xD6, 1) };
        Assert.Equal(1, DdcCi.GetVcp(m, 0xD6));
        Assert.Equal(new byte[] { 0x82, 0x01, 0xD6, 0x6E ^ 0x51 ^ 0x82 ^ 0x01 ^ 0xD6 }, m.Written[0]);

        m.Reply = Reply(0xD6, 4, goodChecksum: false);
        Assert.Equal(-1, DdcCi.GetVcp(m, 0xD6));
        m.Reply = Reply(0x10, 4); // risposta per un altro codice
        Assert.Equal(-1, DdcCi.GetVcp(m, 0xD6));
    }

    [Fact]
    public void Monitor_name_comes_from_the_edid()
    {
        var edid = new byte[128];
        var desc = 54 + 18; // secondo descrittore
        edid[desc + 3] = 0xFC;
        System.Text.Encoding.ASCII.GetBytes("LG ULTRAFINE\n ").CopyTo(edid, desc + 5);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, edid);
            Assert.Equal("LG ULTRAFINE", I2cMonitors.MonitorName(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Pactl_sink_inputs_are_parsed()
    {
        const string text = """
            Sink Input #12
            	Driver: protocol-native.c
            	Owner Module: 9
            	Client: 7
            	Sink: 1
            	Corked: no
            	Properties:
            		media.name = "Playback"
            		application.name = "Firefox"
            		application.process.id = "4242"

            Sink Input #15
            	Sink: 0
            	Corked: yes
            	Properties:
            		application.name = "Varco"
            		application.process.id = "77"
            """;
        var list = Pulse.ParseSinkInputs(text);
        Assert.Equal(2, list.Count);
        Assert.Equal(new Pulse.SinkInput(12, 1, false, 4242, "Firefox"), list[0]);
        Assert.Equal(new Pulse.SinkInput(15, 0, true, 77, "Varco"), list[1]);
    }

    /// <summary>Monitor finto con lo stato di alimentazione (VCP D6) che risponde ai comandi DDC/CI.</summary>
    private sealed class PowerMonitor(string name) : IDdcMonitor
    {
        public volatile int Power = 1;
        private byte[]? _reply;
        public string Name => name;
        public bool Write(ReadOnlySpan<byte> p)
        {
            if (p[1] == 0x03 && p[2] == 0xD6) { Power = p[4]; return true; }
            if (p[1] == 0x01 && p[2] == 0xD6)
            {
                var r = new byte[] { 0x6E, 0x88, 0x02, 0x00, 0xD6, 0x00, 0x00, 0x05, 0x00, (byte)Power, 0 };
                r[10] = DdcCi.Checksum(0x50, r.AsSpan(0, 10));
                _reply = r;
                return true;
            }
            return false;
        }
        public bool Read(Span<byte> reply)
        {
            if (_reply is null) return false;
            _reply.CopyTo(reply);
            return true;
        }
        public void Dispose() { }
    }

    private sealed class FakeDesktop : IDesktop
    {
        public bool Playing;
        public bool? IsLocked() => false;
        public void KeepAwake() { }
        public int DisplayTimeoutSeconds() => 1;
        public bool DisplayRequired() => false;
        public bool IsAudioPlaying(Func<bool> stop) => Playing;
    }

    [Fact]
    public async Task Monitors_go_to_standby_while_controlling_another_pc_and_wake_on_return()
    {
        var monitor = new PowerMonitor("finto");
        var desktop = new FakeDesktop();
        var marker = Path.Combine(Path.GetTempPath(), "varco-standby-" + Guid.NewGuid().ToString("N"));
        using var standby = new MonitorStandby(() => [monitor], desktop, () => true, () => true, () => false, marker);

        standby.OnModeChanged(Varco.Core.Input.InputMode.Controlling, Guid.NewGuid());
        // Il segnaposto si scrive subito dopo aver spento i monitor: si aspettano tutti e due.
        await Until(() => monitor.Power == 4 && File.Exists(marker), 9000);

        standby.OnModeChanged(Varco.Core.Input.InputMode.Local, null);
        await Until(() => monitor.Power == 1 && !File.Exists(marker), 9000);
    }

    [Fact]
    public async Task Monitors_stay_on_while_music_plays_here()
    {
        var monitor = new PowerMonitor("finto");
        var desktop = new FakeDesktop { Playing = true };
        var marker = Path.Combine(Path.GetTempPath(), "varco-standby-" + Guid.NewGuid().ToString("N"));
        using var standby = new MonitorStandby(() => [monitor], desktop, () => true, () => true, () => false, marker);
        standby.OnModeChanged(Varco.Core.Input.InputMode.Controlling, Guid.NewGuid());
        await Task.Delay(6500);
        Assert.Equal(1, monitor.Power);
    }

    private static async Task Until(Func<bool> condition, int timeoutMs)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > until) Assert.Fail("Condizione non raggiunta in tempo");
            await Task.Delay(100);
        }
    }

    [Fact]
    public void FileCopiatiDaLinuxHannoNomiValidiSuWindows()
    {
        Assert.Equal("ora 10_30.txt", Varco.Core.Files.FileOffers.SafeName("ora 10:30.txt"));
        Assert.Equal("a_b_c_.txt", Varco.Core.Files.FileOffers.SafeName("a\\b?c*.txt"));
        Assert.Equal("_..", Varco.Core.Files.FileOffers.SafeName(".."));
        Assert.True(Varco.Core.Files.FileOffer.IsSafeRelativePath(Varco.Core.Files.FileOffers.SafeName("<x>|\"y\"")));
    }

    [Fact]
    public void UriDeiFileSiLegganoESiScrivano()
    {
        Assert.Equal("/home/a b/c.txt", FileReceiver.PathFromUri("file:///home/a%20b/c.txt\r"));
        Assert.Null(FileReceiver.PathFromUri("# commento"));
        Assert.Null(FileReceiver.PathFromUri("https://example.com/x"));
        Assert.Null(FileReceiver.PathFromUri("file://altro-pc/x"));
        Assert.Equal("/tmp/ora 10_30 #1.txt", FileReceiver.PathFromUri(FileReceiver.UriFromPath("/tmp/ora 10_30 #1.txt")));
    }
}
