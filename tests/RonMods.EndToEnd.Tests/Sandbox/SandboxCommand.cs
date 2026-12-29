namespace RonMods.EndToEnd.Tests;

/// <summary>"--sandbox &lt;folder&gt;": builds a sandbox by hand and says how to point the app at it.</summary>
internal static class SandboxCommand
{
    public const string Switch = "--sandbox";

    public static int Run(string[] args)
    {
        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
        {
            Console.Error.WriteLine("用法：--sandbox <文件夹>");
            Console.Error.WriteLine("在这个文件夹里建一套假的 Ready or Not 安装、假的存档目录和一批 Mod 压缩包。文件夹必须是新的、空的，或者是上次建的沙盒。");
            return 2;
        }

        GameSandbox sandbox;
        try
        {
            sandbox = GameSandbox.Create(args[1]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine("没有建成沙盒：" + e.Message);
            return 1;
        }

        Console.WriteLine($"沙盒已建好：{sandbox.Root}");
        Console.WriteLine($"  假游戏目录  {sandbox.GameRoot}");
        Console.WriteLine($"  假存档目录  {sandbox.LocalAppData}");
        Console.WriteLine($"  Mod 压缩包  {sandbox.Downloads}");
        Console.WriteLine($"  Steam 清单  {sandbox.ManifestPath}（build {sandbox.Options.BuildId}）");
        Console.WriteLine();
        Console.WriteLine("用下面的环境变量启动管理器，它就只会读写这个沙盒。");
        Console.WriteLine();
        Console.WriteLine("macOS / Linux：");
        foreach (var (name, value) in sandbox.EnvironmentVariables)
            Console.WriteLine($"export {name}='{value.Replace("'", "'\\''")}'");
        Console.WriteLine();
        Console.WriteLine("Windows PowerShell：");
        foreach (var (name, value) in sandbox.EnvironmentVariables)
            Console.WriteLine($"$env:{name} = '{value.Replace("'", "''")}'");
        Console.WriteLine();
        Console.WriteLine("Downloads 里的压缩包：");
        foreach (var archive in sandbox.Archives)
            Console.WriteLine($"  {archive.FileName}\n      {archive.Purpose}");
        Console.WriteLine();
        Console.WriteLine("想重来就再运行一次同样的命令；用完直接删掉整个文件夹。");
        return 0;
    }
}
