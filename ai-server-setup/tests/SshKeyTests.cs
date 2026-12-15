using System.Diagnostics;
using AiServerSetup;
using Xunit;

public class SshKeyTests
{
    [Fact]
    public void CreatesAKeyOnceAndReusesIt()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ais-key-" + Guid.NewGuid().ToString("n"));
        try
        {
            var first = SshKey.LoadOrCreate(dir);
            var second = SshKey.LoadOrCreate(dir);
            Assert.Equal(first.PublicKey, second.PublicKey);
            Assert.StartsWith("ssh-rsa AAAAB3NzaC1yc2E", first.PublicKey);
            Assert.Contains("BEGIN RSA PRIVATE KEY", first.PrivateKeyPem);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(dir, "id_rsa")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void PublicKeyIsWhatOpenSshDerivesFromThePrivateKey()
    {
        var keygen = new[] { "/usr/bin/ssh-keygen", "/usr/local/bin/ssh-keygen" }.FirstOrDefault(File.Exists);
        if (keygen is null)
            return; // OpenSSH is not installed here; the format test above still runs.
        var dir = Path.Combine(Path.GetTempPath(), "ais-key-" + Guid.NewGuid().ToString("n"));
        try
        {
            var key = SshKey.LoadOrCreate(dir);
            var run = Process.Start(new ProcessStartInfo(keygen, ["-y", "-f", Path.Combine(dir, "id_rsa")]) { RedirectStandardOutput = true })!;
            var derived = run.StandardOutput.ReadToEnd().Trim();
            run.WaitForExit();
            Assert.Equal(derived.Split(' ')[1], key.PublicKey.Split(' ')[1]);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
