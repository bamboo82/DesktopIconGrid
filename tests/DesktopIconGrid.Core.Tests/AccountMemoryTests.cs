using System.Text;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.20.0 plan 52 WP2: the bar's own memory of accounts.</summary>
public sealed class AccountMemoryTests : IDisposable
{
    private const string Password = "pa55-Wörd";
    private readonly string _folder = Directory.CreateTempSubdirectory("dig-accounts-").FullName;

    private string FilePath => Path.Combine(_folder, ProtectedAccountMemory.FileName);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private ProtectedAccountMemory Memory(string owner = "me") => new(FilePath, new FakeProtector(owner));

    [Fact]
    public void An_account_is_remembered_replaced_and_forgotten()
    {
        Assert.Null(Memory().Find(@"\\nas"));
        Assert.True(Memory().Remember(@"\\NAS", "admin", "old"));
        Assert.True(Memory().Remember(@"\\nas", "admin2", Password));
        Assert.True(Memory().Remember(@"\\other", "guest", ""));

        Assert.Equal(new RememberedAccount("admin2", Password), Memory().Find(@"\\Nas"));
        Assert.Equal([(@"\\nas", "admin2"), (@"\\other", "guest")], Memory().List());
        Assert.True(Memory().Forget(@"\\nas"));
        Assert.True(Memory().Forget(@"\\nas"));
        Assert.Null(Memory().Find(@"\\nas"));
        Assert.Equal(@"\\other", Assert.Single(Memory().List()).Target);
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void The_plain_password_is_nowhere_in_the_file_nor_in_the_accounts_text()
    {
        Assert.True(Memory().Remember(@"\\nas", "admin", Password));
        var bytes = File.ReadAllBytes(FilePath);
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Password)));
        Assert.Equal(-1, bytes.AsSpan().IndexOf("pa55"u8)); // nor its plain start, however the rest is escaped
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(Password)));
        Assert.DoesNotContain("pa55", $"{Memory().Find(@"\\nas")}", StringComparison.Ordinal);
    }

    [Fact]
    public void Another_users_entry_reads_as_absent_and_can_be_removed_or_replaced()
    {
        Assert.True(Memory().Remember(@"\\nas", "admin", Password));
        Assert.Null(Memory("another").Find(@"\\nas"));
        Assert.Single(Memory("another").List());
        Assert.True(Memory("another").Remember(@"\\nas", "admin", "new"));
        Assert.Equal("new", Memory("another").Find(@"\\nas")!.Password);
        Assert.True(Memory("another").Forget(@"\\nas"));
        Assert.Empty(Memory().List());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"accounts\":7}")]
    [InlineData("{\"accounts\":[{\"target\":\"a\",\"target\":\"b\"}]}")]
    public void A_broken_file_is_kept_aside(string content)
    {
        File.WriteAllText(FilePath, content);
        Assert.Null(Memory().Find("a"));
        Assert.Single(Directory.GetFiles(_folder, "accounts.json.corrupt-*"));
        Assert.True(Memory().Remember("a", "u", "p"));
    }

    [Fact]
    public void A_password_that_cannot_be_protected_is_not_kept_and_not_logged()
    {
        Assert.False(new ProtectedAccountMemory(FilePath, new FailingProtector()).Remember(@"\\nas", "admin", "unkept-word"));
        Assert.False(File.Exists(FilePath));
        Assert.DoesNotContain(Diagnostics.AppLog.Default.Snapshot(), entry => entry.Message.Contains("unkept-word", StringComparison.Ordinal));
    }

    private sealed class FakeProtector(string owner) : ISecretProtector
    {
        public string Protect(string secret) => Convert.ToBase64String(Encoding.UTF8.GetBytes(owner + "\n" + secret));

        public string? Unprotect(string protectedValue)
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue)).Split('\n', 2);
            return parts[0] == owner ? parts[1] : null;
        }
    }

    private sealed class FailingProtector : ISecretProtector
    {
        public string Protect(string secret) => throw new InvalidOperationException(secret);

        public string? Unprotect(string protectedValue) => throw new InvalidOperationException(protectedValue);
    }
}
