using System;
using System.Runtime.CompilerServices;
using RvtParamSwapper.App.Services;

namespace RvtParamSwapper.App
{
    internal static class EntryPoint
    {
        [STAThread]
        public static void Main()
        {
            EmbeddedAssemblyLoader.Register();
            RunWpfApp();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunWpfApp()
        {
            var app = new App();
            app.InitializeComponent();
            app.Run();
        }
    }
}
