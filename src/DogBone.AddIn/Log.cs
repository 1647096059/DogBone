using System.IO;
namespace DogBone.AddIn;
public static class Log {
    public static string FilePath=>System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DogBone","addin.log");
    public static void Error(Exception e) {try{Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);System.IO.File.AppendAllText(FilePath,DateTime.Now.ToString("s")+" "+e+Environment.NewLine);}catch{/* Diagnostics must not interrupt the host. */}}
}
