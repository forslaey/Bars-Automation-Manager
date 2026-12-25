using System;
namespace ServiceTool {
 internal static class ReleaseNotesTests {
   public static int Main() {
     var v=typeof(AboutDialog).Assembly.GetName().Version;
     if(String.IsNullOrWhiteSpace(ReleaseNotesWindow.InstalledNotes(v))) throw new Exception("Missing release notes "+v);
     Console.WriteLine("PASS release notes "+v); return 0;
   }
 }
}
