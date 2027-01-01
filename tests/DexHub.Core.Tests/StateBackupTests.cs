using DexHub.Core.Emulation;
using Xunit;

namespace DexHub.Core.Tests;

public sealed class StateBackupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dexhub-test").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void BehaeltNurDieLetztenZehnUndFremdeDateien()
    {
        var foreign = Path.Combine(_dir, "meins.state.gz");
        File.WriteAllText(foreign, "x");
        var start = new DateTime(2026, 12, 29, 12, 0, 0);
        for (int i = 0; i < 13; i++) StateBackups.Write(_dir, [(byte)i, 1, 2], start.AddMinutes(5 * i));

        var list = StateBackups.List(_dir);
        Assert.Equal(10, list.Count);
        Assert.Equal(start.AddMinutes(60), list[0].Time);
        Assert.Equal(start.AddMinutes(15), list[^1].Time);
        Assert.Equal(new byte[] { 12, 1, 2 }, StateBackups.Read(list[0].Path));
        Assert.True(File.Exists(foreign));
    }

    [Fact]
    public void NurNachAbsturzUndWennNichtNeuerGespeichert()
    {
        var srm = Path.Combine(_dir, "spiel.srm");
        StateBackups.MarkRunning(_dir);
        Assert.Null(StateBackups.AfterCrash(_dir, srm)); // noch keine Sicherung
        var path = StateBackups.Write(_dir, [1], DateTime.Now);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        Assert.NotNull(StateBackups.AfterCrash(_dir, srm));

        File.WriteAllText(srm, "neuer");
        File.SetLastWriteTimeUtc(srm, DateTime.UtcNow.AddMinutes(2));
        Assert.Null(StateBackups.AfterCrash(_dir, srm));

        File.Delete(srm);
        StateBackups.ClearRunning(_dir);
        Assert.Null(StateBackups.AfterCrash(_dir, srm)); // sauber beendet
    }
}
