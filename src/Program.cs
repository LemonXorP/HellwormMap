using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("地狱蠕虫地图")]
[assembly: AssemblyDescription("暗黑破坏神 IV 地狱狂潮小地图伏击提示")]
[assembly: AssemblyVersion("1.3.0.0")]

namespace HellwormMap
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool first;
            using (var mutex = new Mutex(true, @"Local\HellwormMap_Desktop", out first)) {
                if (!first) {
                    MessageBox.Show("地图已打开，可从任务栏切回。", "地狱蠕虫地图"); return;
                }
                try {
                    var maps = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "maps");
                    using (var window = new CoordinateWindow(maps)) Application.Run(window);
                } catch (Exception ex) {
                    MessageBox.Show("地图未能打开。请确认程序旁边有完整的 maps 文件夹。\n\n" + ex.Message,
                        "地狱蠕虫地图", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }
    }
}
