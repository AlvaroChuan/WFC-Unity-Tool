using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace WFC.Benchmark.Editor
{
    /// <summary>
    /// Bakes the git commit into player builds (environment.json of a standalone run, ADR-002): writes
    /// Resources/WfcBuildInfo.txt before the build and deletes it afterwards (the file is git-ignored).
    /// </summary>
    public sealed class BuildInfoHook : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        public const string Dir = "Assets/WFC/Benchmark/Resources";
        public static string FilePath => Dir + "/" + EnvironmentInfo.BuildInfoResource + ".txt";

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            string commit = EnvironmentInfo.Git("rev-parse HEAD");
            bool dirty = !string.IsNullOrEmpty(EnvironmentInfo.Git("status --porcelain --untracked-files=no"));
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, (string.IsNullOrEmpty(commit) ? "unknown" : commit) + "\n" + (dirty ? "dirty" : "clean") + "\n");
            AssetDatabase.ImportAsset(FilePath);
        }

        public void OnPostprocessBuild(BuildReport report) => AssetDatabase.DeleteAsset(FilePath);
    }
}
