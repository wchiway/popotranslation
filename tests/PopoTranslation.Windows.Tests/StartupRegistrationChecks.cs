using System;
using System.Collections.Generic;
using popotranslation.Services;

internal static class StartupRegistrationChecks
{
    public static void Run()
    {
        const string path = @"C:\Program Files\PopoTranslation\popotranslation.exe";
        var normal = StartupRegistration.CreateCommand(path, silent: false);
        var silentCommand = StartupRegistration.CreateCommand(path, silent: true);
        Check(normal == $"\"{path}\"", "普通启动命令必须引用含空格的可执行文件路径");
        Check(silentCommand == $"\"{path}\" --startup-silent", "静默启动命令必须引用路径并附带完整参数");
        Check(StartupRegistration.TryReadOwnedCommand(normal, path, out var silent) && !silent,
            "旧的不带参数命令应识别为普通启动");
        Check(StartupRegistration.TryReadOwnedCommand(silentCommand, path, out silent) && silent,
            "静默启动命令应回读标记");
        Check(!StartupRegistration.TryReadOwnedCommand(null, path, out _) &&
              !StartupRegistration.TryReadOwnedCommand("\"C:\\Other\\popotranslation.exe\"", path, out _) &&
              !StartupRegistration.TryReadOwnedCommand(normal + " --other", path, out _) &&
              !StartupRegistration.TryReadOwnedCommand(new object(), path, out _),
            "未设置、其他路径、未知参数和非字符串值都不得认成本应用启动项");
        Check(!StartupRegistration.IsSilentLaunch(["C:\\Program Files\\popotranslation.exe --startup-silent"]) &&
              StartupRegistration.IsSilentLaunch([path, "--startup-silent"]) &&
              !StartupRegistration.IsSilentLaunch([path, "x--startup-silent"]) &&
              !StartupRegistration.IsSilentLaunch([path, "--startup-silentx"]),
            "只应从首项之后匹配完整的静默参数");

        var value = (object?)null;
        object? Read() => value;
        void Write(string command) => value = command;
        void Delete() => value = null;
        StartupRegistration.Update(true, false, path, Read, Write, Delete);
        Check(Equals(value, normal), "未启用切换为普通启动应写入普通命令");
        StartupRegistration.Update(true, true, path, Read, Write, Delete);
        Check(Equals(value, silentCommand), "普通启动切换为静默应更新参数");
        StartupRegistration.Update(true, false, path, Read, Write, Delete);
        Check(Equals(value, normal), "静默启动切换为普通应移除参数");
        StartupRegistration.Update(false, true, path, Read, Write, Delete);
        Check(value is null, "禁用静默启动应删除完整的本应用启动项");

        var conflict = "\"C:\\Other\\popotranslation.exe\" --startup-silent";
        value = conflict;
        Throws(() => StartupRegistration.Update(true, false, path, Read, Write, Delete), "不得覆盖其他路径启动项");
        Check(Equals(value, conflict), "拒绝覆盖后必须保留冲突条目");
        Throws(() => StartupRegistration.Update(false, false, path, Read, Write, Delete), "不得删除其他路径启动项");
        Check(Equals(value, conflict), "拒绝删除后必须保留冲突条目");
        var unownedCommand = normal + " --other";
        value = unownedCommand;
        Throws(() => StartupRegistration.Update(true, true, path, Read, Write, Delete), "不得覆盖带有未知参数的启动项");
        Check(Equals(value, unownedCommand), "拒绝覆盖未知参数后必须保留原命令");
        Throws(() => StartupRegistration.Update(false, false, path, Read, Write, Delete), "不得删除带有未知参数的启动项");
        Check(Equals(value, unownedCommand), "拒绝删除未知参数后必须保留原命令");
        value = 17;
        Throws(() => StartupRegistration.Update(true, false, path, Read, Write, Delete), "不得覆盖非字符串启动项");
        Check(Equals(value, 17), "拒绝覆盖非字符串项后必须保持原值");
        Throws(() => StartupRegistration.Update(false, false, path, Read, Write, Delete), "不得删除非字符串启动项");
        Check(Equals(value, 17), "拒绝删除非字符串项后必须保持原值");

        value = null;
        Throws(() => StartupRegistration.Update(true, false, path, Read,
            _ => value = "unrelated", Delete), "写入后读回不一致必须抛错");
        value = null;
        StartupRegistration.Update(true, false, path, Read, Write, Delete);

        var boundaryPath = "C:\\" + new string('a', 235) + "\\popotranslation.exe";
        Check(StartupRegistration.CreateCommand(boundaryPath, false).Length == 260,
            "260 字符的启动命令应可接受");
        var tooLongPath = "C:\\" + new string('a', 236) + "\\popotranslation.exe";
        Throws(() => StartupRegistration.CreateCommand(tooLongPath, false), "超过 260 字符的普通命令必须拒绝");
        Throws(() => StartupRegistration.CreateCommand(boundaryPath, true), "加静默参数后超过 260 字符必须拒绝");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Throws(Action action, string message)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException(message);
    }
}
