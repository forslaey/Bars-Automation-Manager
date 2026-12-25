using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace ServiceTool
{
    internal static class OptimizationParityTests
    {
        private static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
        }

        [STAThread]
        private static int Main()
        {
            try
            {
                var files = Enumerable.Range(0, 120).ToArray();
                var result = ZipCheckBatch.Run(files, i => i % 3 == 0, (i, ct) => i, CancellationToken.None, fileWorkers: 2);
                Check(files.SequenceEqual(result), "Mixed batch order");
                Check(LibraryDiscovery.ReadLanes(@"\\example\kit", 4) == 1, "UNC must be sequential");
                using (var stop = new CancellationTokenSource())
                {
                    bool laterPhase = false;
                    try
                    {
                        ZipCheckBatch.Run(files, i => i > 50, (i, ct) => {
                            if (i > 50) laterPhase = true;
                            stop.Cancel();
                            return i;
                        }, stop.Token, fileWorkers: 2);
                        throw new Exception("Cancellation ignored");
                    }
                    catch (OperationCanceledException) { Check(stop.IsCancellationRequested && !laterPhase, "Reads after cancellation"); }
                }
                var parser = new JavaScriptSerializer();
                Func<int, string> json = offset => parser.Serialize(new {
                    _embedded = new { total = 4, limit = 2, offset = offset,
                        items = Enumerable.Range(offset, 2).Select(i => new {
                            type = "file", path = "/файл " + i + ".zip", size = 8000000000L + i,
                            sha256 = new string('a', 64), unused = new string('z', 34000)
                        }).ToArray() }
                });
                int pages = 0;
                var rows = YandexBundleSource.ScanPages("/", null, (path, offset) => {
                    Check(offset == 2 * pages++, "Page offset");
                    string compact = RustArchiveProjection.BundlePage(json(offset));
                    if (Environment.Is64BitProcess &&
                        Assembly.GetExecutingAssembly().GetManifestResourceInfo("BARS.ZipCrc") != null)
                        Check(compact.Length < 1000, "Rust projection unavailable");
                    return parser.Deserialize<Dictionary<string, object>>(compact);
                }, CancellationToken.None);
                Check(pages == 2 && rows.Count == 4, "Missing file");
                for (int i = 0; i < rows.Count; i++)
                    Check(rows[i].Path == "/файл " + i + ".zip" && rows[i].Size == 8000000000L + i &&
                        rows[i].Sha256 == new string('a', 64), "File metadata");
                foreach (string invalid in new[] { "{}", "{\"_embedded\":{\"items\":[]}}", "{\"_embedded\":{\"total\":1,\"total\":2,\"items\":[]}}" })
                {
                    string body = new string(' ', 70000) + invalid;
                    Check(RustArchiveProjection.BundlePage(body) == body, "Fallback must preserve invalid page");
                }
                var setter = typeof(ModuleJournalPopup).GetMethod("SetText", BindingFlags.NonPublic | BindingFlags.Static);
                using (var form = new Form())
                using (var viewer = new JournalTextBox { Dock = DockStyle.Fill, FollowUpdates = true })
                {
                    form.Controls.Add(viewer);
                    form.Show();
                    Action<string> update = s => { setter.Invoke(null, new object[] { viewer, s }); Application.DoEvents(); Check(viewer.Text == s, "Lost text"); };
                    string prefix = string.Join("\r\n", Enumerable.Repeat("Проверка обновления журнала", 1800));
                    update(prefix);
                    viewer.Select(5, 6);
                    update(prefix + "\r\nНовая запись");
                    Check(viewer.SelectionStart == 5 && viewer.SelectionLength == 6, "Lost selection");
                    Check(viewer.ClientRectangle.Contains(viewer.GetPositionFromCharIndex(viewer.TextLength - 1)), "Hidden tail");
                    update("Другой файл");
                    update("");
                    form.Close();
                }
                Console.WriteLine("PASS: ordered reads, cancellation, UNC, pagination, 64-bit sizes, Unicode, fallback, long journal, selection and visible tail.");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { EmbeddedHelpers.Cleanup(); }
        }
    }
}
