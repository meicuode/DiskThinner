namespace DiskThinner.AI.Tests;

public class RedactorTests
{
    internal static RedactionContext Context(string user = "demo", string machine = "DESKTOP-7Q2", params string[] otherNames) => new()
    {
        Profile = $@"C:\Users\{user}",
        LocalAppData = $@"C:\Users\{user}\AppData\Local",
        RoamingAppData = $@"C:\Users\{user}\AppData\Roaming",
        ProfilesRoot = @"C:\Users",
        UserName = user,
        MachineName = machine,
        OtherNames = otherNames,
    };

    [Theory]
    [InlineData(@"C:\Users\demo\AppData\Local\ms-playwright", @"%LOCALAPPDATA%\ms-playwright")]
    [InlineData(@"c:\users\DEMO\appdata\roaming\Electron", @"%APPDATA%\Electron")]
    [InlineData(@"C:\Users\demo\AppData\LocalLow\Unity", @"%LOCALLOW%\Unity")]
    [InlineData(@"C:\Users\demo\.cache", @"%USERPROFILE%\.cache")]
    [InlineData(@"C:\Users\demo", "%USERPROFILE%")]
    [InlineData(@"写入进程 node.exe ← C:\Users\demo\bin\x.exe", @"写入进程 node.exe ← %USERPROFILE%\bin\x.exe")]
    public void CurrentUserDirectoriesBecomeTokens(string input, string expected)
    {
        Assert.Equal(expected, new Redactor(Context()).Text(input));
    }

    [Fact]
    public void OtherUsersAreNumberedConsistently()
    {
        var r = new Redactor(Context());
        Assert.Equal(@"C:\Users\<user2>\a", r.Text(@"C:\Users\alice\a"));
        Assert.Equal(@"C:\Users\<user3>\b", r.Text(@"C:\Users\bob\b"));
        Assert.Equal(@"C:\Users\<user2>\c", r.Text(@"C:\Users\ALICE\c"));
        Assert.Equal(@"C:\Users\Public\Documents", r.Text(@"C:\Users\Public\Documents"));
    }

    /// <summary>名字以当前用户名开头的另一个用户，不能被当成当前用户的目录。</summary>
    [Fact]
    public void SimilarUserNameIsAnotherUser()
    {
        Assert.Equal(@"C:\Users\<user2>\x", new Redactor(Context()).Text(@"C:\Users\demo2\x"));
    }

    [Fact]
    public void UserAndMachineNamesAreReplacedAnywhere()
    {
        var r = new Redactor(Context());
        Assert.Equal("<user>-backup", r.Text("demo-backup"));
        Assert.Equal(@"\\<computer>\share", r.Text(@"\\desktop-7q2\share"));
        Assert.Equal("<user> Corp", r.Text("Demo Corp"));
    }

    [Fact]
    public void ShortUserNameOnlyAsWholeWord()
    {
        var r = new Redactor(Context(user: "li"));
        Assert.Equal(@"D:\<user>\client", r.Text(@"D:\li\client"));
        Assert.Equal("library", r.Text("library"));
    }

    /// <summary>用户名是 user 时，不能把已经换上的 %USERPROFILE% 再换坏。</summary>
    [Fact]
    public void TokensSurviveUserNameReplacement()
    {
        var r = new Redactor(Context(user: "user"));
        Assert.Equal(@"%USERPROFILE%\Documents", r.Text(@"C:\Users\user\Documents"));
        Assert.Equal(@"%LOCALAPPDATA%\<user>-data", r.Text(@"C:\Users\user\AppData\Local\user-data"));
    }

    [Fact]
    public void OtherNamesAreReplaced()
    {
        var r = new Redactor(Context("demo", "PC", "Zhang San"));
        Assert.Equal("<user> 的项目", r.Text("zhang san 的项目"));
    }

    [Fact]
    public void EmailAndSidAreReplacedButNotGuids()
    {
        var r = new Redactor(Context());
        Assert.Equal("账户 <email>", r.Text("账户 a.b+x@example.com"));
        Assert.Equal(@"HKU\<sid>\Software", r.Text(@"HKU\S-1-5-21-1004336348-1177238915-682003330-1001\Software"));
        const string guid = "{3F2504E0-4F89-11D3-9A0C-0305E82C3301}";
        Assert.Equal(guid, r.Text(guid));
        const string hex = "0c5e2a9f7b1d4e6a8c3f5b7d9e1a2c4e";
        Assert.Equal(hex, r.Text(hex));
    }
}
