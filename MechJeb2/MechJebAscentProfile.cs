using System;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace MuMech
{
    /// <summary>
    /// 从 AscentPlanner 生成的弹道文件读取俯仰角表。
    ///
    /// 文件位置固定：GameData/AscentPlanner/Plugins/PluginData/ascent_profile.cfg
    /// 内容：craft / created / duration / step / lastStage / count / pitch（空格分隔的俯仰角，度）
    ///
    /// 这个类只负责"读 + 查表"，不参与任何控制逻辑；读失败时由调用方保持 MJ 原有行为并给出提示。
    /// </summary>
    public sealed class MechJebAscentProfile
    {
        public const string RelativePath = "GameData/AscentPlanner/Plugins/PluginData/ascent_profile.cfg";

        public string   Craft     = "";
        public double   Created;
        public double   Duration;
        public double   Step      = 0.1;
        public int      LastStage;
        public float[]  Pitch     = new float[0];

        public static string FilePath => Path.Combine(KSPUtil.ApplicationRootPath, RelativePath);

        public bool Valid => Pitch.Length >= 2 && Duration > 0 && Step > 0;

        /// <summary>按发动机时间查表（线性插值，超界取端点）</summary>
        public double PitchAt(double tEngine)
        {
            if (Pitch.Length == 0) return 90.0;

            double x = tEngine / Step;

            if (x <= 0) return Pitch[0];
            if (x >= Pitch.Length - 1) return Pitch[Pitch.Length - 1];

            int    i = (int)x;
            double f = x - i;

            return Pitch[i] * (1.0 - f) + Pitch[i + 1] * f;
        }

        /// <summary>读取弹道文件；失败时返回 null，error 给出原因</summary>
        public static MechJebAscentProfile TryLoad(out string error)
        {
            error = "";

            try
            {
                string path = FilePath;

                if (!File.Exists(path))
                {
                    error = "未找到弹道文件（先用 AscentPlanner 计算一次弹道）";
                    return null;
                }

                ConfigNode node = ConfigNode.Load(path);

                if (node == null)
                {
                    error = "弹道文件无法解析";
                    return null;
                }

                var profile = new MechJebAscentProfile
                {
                    Craft     = node.GetValue("craft") ?? "",
                    Created   = Parse(node, "created"),
                    Duration  = Parse(node, "duration"),
                    Step      = Parse(node, "step", 0.1),
                    LastStage = (int)Parse(node, "lastStage")
                };

                string pitch = node.GetValue("pitch");

                if (string.IsNullOrEmpty(pitch))
                {
                    error = "弹道文件里没有 pitch 数据";
                    return null;
                }

                string[] parts = pitch.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

                profile.Pitch = new float[parts.Length];

                for (int i = 0; i < parts.Length; i++)
                    profile.Pitch[i] = float.Parse(parts[i], CultureInfo.InvariantCulture);

                if (!profile.Valid)
                {
                    error = "弹道数据无效（时长或点数不足）";
                    return null;
                }

                return profile;
            }
            catch (Exception e)
            {
                error = e.Message;
                return null;
            }
        }

        private static double Parse(ConfigNode node, string key, double fallback = 0.0)
        {
            string text = node.GetValue(key);

            if (text == null) return fallback;

            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? value
                : fallback;
        }
    }
}
