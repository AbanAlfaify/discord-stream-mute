using System;

namespace DiscordStreamMute.Tests
{
    // The test exe's entry point (build.ps1 -Test compiles it with
    // /main:DiscordStreamMute.Tests.TestProgram), so the shipped exe has no test modes.
    internal static class TestProgram
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0] : "";
            if (mode == "unit") return PresenterTests.Run();
            Console.WriteLine("DiscordStreamMute.Tests.exe unit");
            return 2;
        }
    }
}
