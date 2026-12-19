using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace EasyBuilder
{
    /// <summary>Reads Easy Builder's -eb… arguments for the command-line entry points, and ends a batch-mode run.</summary>
    internal static class CommandLine
    {
        public static string[] Arguments => Environment.GetCommandLineArgs();

        /// <summary>The value after <paramref name="name"/>, or null when it isn't given.</summary>
        public static string Get(string[] args, string name)
        {
            var index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        public static bool Has(string[] args, string name) => Array.IndexOf(args, name) >= 0;

        /// <summary>The entries of a "a;b" value, trimmed; empty when it isn't given.</summary>
        public static List<string> GetList(string[] args, string name) =>
            (Get(args, name) ?? string.Empty)
            .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.Trim())
            .Where(entry => entry.Length > 0)
            .ToList();

        /// <summary>An asset by its path or GUID, or null.</summary>
        public static T LoadAsset<T>(string pathOrGuid) where T : UnityEngine.Object
        {
            var path = AssetDatabase.GUIDToAssetPath(pathOrGuid);
            return AssetDatabase.LoadAssetAtPath<T>(string.IsNullOrEmpty(path) ? pathOrGuid : path);
        }

        /// <summary>Quits Unity with exit code 0 or 1 in batch mode; leaves an open editor running.</summary>
        public static void Exit(bool success)
        {
            if (Application.isBatchMode)
                EditorApplication.Exit(success ? 0 : 1);
        }
    }
}
