using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace KomariAR.EditorTools
{
    /// <summary>
    /// 開いているエディタを外(ターミナルや Claude Code)から操作するための小さな窓口。
    /// プロジェクト直下の Temp/KomariRemote/command.txt に書かれた命令を実行し、結果を result.txt に書く。
    ///   refresh : アセットを再インポートする(スクリプトの再コンパイル)
    ///   setup   : KomariAR > Setup の 1 と 2 を実行する
    ///   build   : KomariAR > Build > Build APK を実行する
    /// 使わないなら、このファイルは消してよい。
    /// </summary>
    [InitializeOnLoad]
    static class KomariRemote
    {
        const string k_Folder = "Temp/KomariRemote";
        const string k_CommandPath = k_Folder + "/command.txt";
        const string k_ResultPath = k_Folder + "/result.txt";

        static double s_NextCheck;

        static KomariRemote()
        {
            EditorApplication.update += Poll;
        }

        static void Poll()
        {
            if (EditorApplication.timeSinceStartup < s_NextCheck)
                return;
            s_NextCheck = EditorApplication.timeSinceStartup + 1.0;

            if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            if (!File.Exists(k_CommandPath))
                return;

            var command = File.ReadAllText(k_CommandPath).Trim();
            File.Delete(k_CommandPath);

            string result;
            try
            {
                result = Run(command);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                result = "error: " + e.Message;
            }

            Directory.CreateDirectory(k_Folder);
            File.WriteAllText(k_ResultPath, command + " -> " + result + "\n");
        }

        static string Run(string command)
        {
            switch (command)
            {
                case "refresh":
                    // コンパイルが走るとドメインが再読み込みされるので、結果は先に書いておく。
                    Directory.CreateDirectory(k_Folder);
                    File.WriteAllText(k_ResultPath, "refresh -> started\n");
                    AssetDatabase.Refresh();
                    return "ok";

                case "setup":
                    KomariProjectSetup.ApplyProjectSettings();
                    WindowPrototypeBuilder.BuildPrefabAndScene(askToSave: false);
                    return "ok";

                case "build":
                    return KomariBuild.BuildApk() ? "ok" : "failed";

                default:
                    return "unknown command";
            }
        }
    }
}
