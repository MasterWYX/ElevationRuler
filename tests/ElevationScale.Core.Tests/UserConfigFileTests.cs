using System;
using System.IO;
using System.Linq;
using System.Text;
using ElevationScale.Core.Library;
using Xunit;

/// <summary>TECH-23：所选定义库路径写入用户配置文件。</summary>
public sealed class UserConfigFileTests : IDisposable
{
    const string Name = DefinitionLibrary.ConfigVariable;
    readonly string _dir = Path.Combine(Path.GetTempPath(), "er-ucf-" + Guid.NewGuid().ToString("N"));
    readonly string _file;

    public UserConfigFileTests()
    {
        Directory.CreateDirectory(_dir);
        _file = Path.Combine(_dir, "Personal.ucf");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void ReplacesOnlyTheTargetLine_KeepingOtherLinesBomAndNewlines()
    {
        string before = "_USTN_USERDESCR = User\r\nMS_ADDINPATH > D:/plugins/\r\n" + Name + " = C:\\old\\lib.xml\r\nMS_DGNAPPS > bridge.dll\r\n";
        File.WriteAllText(_file, before, new UTF8Encoding(true));
        string value = @"D:\标尺库\团队 定义库.xml";

        UserConfigFile.SetVariable(_file, Name, value);

        var bytes = File.ReadAllBytes(_file);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        Assert.Equal(before.Replace(@"C:\old\lib.xml", value), File.ReadAllText(_file));
        Assert.Equal(value, UserConfigFile.GetVariable(_file, Name));
        Assert.Equal(new[] { "Personal.ucf" }, Directory.GetFiles(_dir).Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public void AppendsWhenUndefined_KeepingNewlineStyleAndPlainEncoding()
    {
        File.WriteAllBytes(_file, Encoding.ASCII.GetBytes("_USTN_USERDESCR = User\nMS_DGNAPPS > bridge.dll"));

        UserConfigFile.SetVariable(_file, Name, @"C:\libs\a.xml");

        var bytes = File.ReadAllBytes(_file);
        Assert.Equal("_USTN_USERDESCR = User\nMS_DGNAPPS > bridge.dll\n" + Name + " = C:\\libs\\a.xml\n", Encoding.ASCII.GetString(bytes));
        Assert.NotEqual(0xEF, bytes[0]);
    }

    [Fact]
    public void CollapsesDuplicateDefinitions_IgnoringCaseAndOperators()
    {
        File.WriteAllText(_file, "A = 1\r\n" + Name.ToLowerInvariant() + " : C:\\first.xml\r\nB = 2\r\n  " + Name + " > C:\\second.xml\r\n", new UTF8Encoding(true));

        UserConfigFile.SetVariable(_file, Name, @"C:\final.xml");

        Assert.Equal("A = 1\r\n" + Name + " = C:\\final.xml\r\nB = 2\r\n", File.ReadAllText(_file));
    }

    [Fact]
    public void NonAsciiValueInFileWithoutBom_IsWrittenAsUtf8WithBom()
    {
        File.WriteAllBytes(_file, Encoding.ASCII.GetBytes("A = 1\r\n"));

        UserConfigFile.SetVariable(_file, Name, @"D:\高程标尺\库.xml");

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(_file).Take(3).ToArray());
        Assert.Equal(@"D:\高程标尺\库.xml", UserConfigFile.GetVariable(_file, Name));
        Assert.StartsWith("A = 1\r\n", File.ReadAllText(_file));
    }

    [Fact]
    public void CreatesMissingFile_AndRejectsUnusableInput()
    {
        UserConfigFile.SetVariable(_file, Name, @"C:\libs\a.xml");
        Assert.Equal(Name + " = C:\\libs\\a.xml\r\n", File.ReadAllText(_file));
        Assert.Null(UserConfigFile.GetVariable(_file, "OTHER"));
        Assert.Null(UserConfigFile.GetVariable(Path.Combine(_dir, "none.ucf"), Name));

        Assert.Throws<ArgumentException>(() => UserConfigFile.SetVariable(_file, Name, "a\r\nMS_ADDINPATH = x"));
        Assert.Throws<ArgumentException>(() => UserConfigFile.SetVariable("", Name, "a"));
        Assert.Throws<ArgumentException>(() => UserConfigFile.SetVariable(_file, " ", "a"));
        Assert.Equal(Name + " = C:\\libs\\a.xml\r\n", File.ReadAllText(_file));
    }
}
