using System;
using UnityEngine;

namespace ReAtmo
{
    public static class Log
    {
        private const string Tag = "[ReAtmo] ";

        public static void Info(string message) { Debug.Log(Tag + message); }
        public static void Warn(string message) { Debug.LogWarning(Tag + message); }
        public static void Error(string message) { Debug.LogError(Tag + message); }
        public static void Exception(string context, Exception e) { Debug.LogError(Tag + context + ": " + e); }
    }
}
