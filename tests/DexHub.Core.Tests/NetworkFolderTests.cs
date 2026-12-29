using DexHub.Core.Settings;
using Xunit;

namespace DexHub.Core.Tests;

public class NetworkFolderTests
{
    [Theory]
    [InlineData("/run/user/1000/kio-fuse-AbCdEf/smb/nas.local/ROMs/", "smb://nas.local/ROMs")]
    [InlineData("/run/user/1000/kio-fuse-AbCdEf/smb/ich@nas/Meine Spiele/nds#1", "smb://ich@nas/Meine%20Spiele/nds%231")]
    [InlineData("/home/ich/ROMs", null)]
    public void KioUrl(string folder, string? expected) => Assert.Equal(expected, NetworkFolder.KioUrl(folder));

    [Fact]
    public void BusctlAntwort()
    {
        Assert.Equal("/run/user/1000/kio-fuse-x/smb/a", NetworkFolder.ParseBusctlPath("""{"type":"s","data":["/run/user/1000/kio-fuse-x/smb/a"]}"""));
        Assert.Null(NetworkFolder.ParseBusctlPath(null));
        Assert.Null(NetworkFolder.ParseBusctlPath("Call failed"));
    }

    [Fact]
    public void VorhandenerOrdnerBleibt() => Assert.Equal(Path.GetTempPath(), NetworkFolder.Resolve(Path.GetTempPath()));
}
