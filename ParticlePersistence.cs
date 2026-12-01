using System;
using ADOFAI;
using UnityEngine;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 把粒子面板改过的模块值**写回事件数据**（落盘）。
    ///
    /// 键名来自事件属性表的实测清单（`AddParticle` 共 37 项），对应关系：
    ///
    ///   maxParticles        ↔ main.maxParticles
    ///   simulationSpeed     ↔ main.simulationSpeed（事件里是百分比）
    ///   playDuration        ↔ main.duration
    ///   loop                ↔ main.loop
    ///   particleLifetime    ↔ main.startLifetime（FloatPair）
    ///   particleSize        ↔ main.startSize（FloatPair，事件里是百分比）
    ///   startRotation       ↔ main.startRotation（FloatPair，度）
    ///   color               ↔ main.startColor（MinMaxGradient）
    ///   emissionRate        ↔ emission.rateOverTime（FloatPair）
    ///   arc                 ↔ shape.arc（度）
    ///   randomTextureTiling ↔ 渲染器材质 mainTextureScale
    ///
    /// 写回走 `EditorPropertyPanel.Commit`，所以只读拦截、撤销历史都沿用同一条路。
    /// </summary>
    internal static class ParticlePersistence
    {
        internal static void Apply(EditorStudioOverlay overlay, LevelEvent target,
            ParticleSystem system)
        {
            if (overlay == null || target == null || system == null
                || target.info == null || target.info.propertiesInfo == null)
            {
                return;
            }
            if (!overlay.AllowEdit())
            {
                return;
            }

            ParticleSystem.MainModule main = system.main;
            ParticleSystem.EmissionModule emission = system.emission;
            ParticleSystem.ShapeModule shape = system.shape;

            Commit(overlay, target, "maxParticles", main.maxParticles);
            Commit(overlay, target, "simulationSpeed", main.simulationSpeed * 100f);
            Commit(overlay, target, "playDuration", main.duration);
            Commit(overlay, target, "loop", main.loop);

            Commit(overlay, target, "particleLifetime", Pair(main.startLifetime));
            Commit(overlay, target, "particleSize",
                Scale(Pair(main.startSize), 100f));
            Commit(overlay, target, "startRotation",
                Scale(Pair(main.startRotation), Mathf.Rad2Deg));
            Commit(overlay, target, "emissionRate", Pair(emission.rateOverTime));
            Commit(overlay, target, "arc", shape.arc * Mathf.Rad2Deg);

            Color color = main.startColor.color;
            Commit(overlay, target, "color",
                new ADOFAI.Editor.Models.SerializedMinMaxGradient
                {
                    mode = ParticleSystemGradientMode.TwoColors,
                    color1 = EditorPropertyPanel.ColorToHex(color),
                    color2 = EditorPropertyPanel.ColorToHex(color)
                });

            // ── 变换页那五项 ──────────────────────────────────
            //
            // 探针打出了事件的完整键名：`velocity`、`velocityLimitOverLifetime`、
            // `rotationOverTime`、`colorOverLifetime`、`sizeOverLifetime` **一直都在**，
            // 但映射表里没有它们 —— 所以变换页改了**永远存不下去**。
            ParticleSystem.VelocityOverLifetimeModule velocity = system.velocityOverLifetime;
            CommitAdaptive(overlay, target, "velocity",
                new Vector2(velocity.x.constant, velocity.y.constant));

            ParticleSystem.LimitVelocityOverLifetimeModule limit = system.limitVelocityOverLifetime;
            CommitAdaptive(overlay, target, "velocityLimitOverLifetime",
                new Tuple<float, float>(limit.limit.constantMin, limit.limit.constantMax));

            ParticleSystem.RotationOverLifetimeModule rotation = system.rotationOverLifetime;
            CommitAdaptive(overlay, target, "rotationOverTime",
                new Tuple<float, float>(rotation.z.constantMin, rotation.z.constantMax));

            CommitAdaptive(overlay, target, "colorOverLifetime",
                system.colorOverLifetime.enabled);
            CommitAdaptive(overlay, target, "sizeOverLifetime",
                system.sizeOverLifetime.enabled);
            ParticleSystemRenderer renderer = system.GetComponent<ParticleSystemRenderer>();
            if (renderer != null && renderer.material != null)
            {
                Commit(overlay, target, "randomTextureTiling",
                    renderer.material.mainTextureScale);
            }
        }

        /// <summary>
        /// 写一个键 —— **值没变就不写**。
        ///
        /// 这条守卫是「根治」的一部分：现在每次提交都会调一次 `Apply`，
        /// 而 `Apply` 会遍历全部映射键。不做差异判断的话，改一个数字会
        /// **产生十来条撤销记录**，Ctrl+Z 要按十几次才退得回去。
        /// </summary>
        /// <summary>
        /// 按**事件里已有的那个值的类型**来写。
        ///
        /// 这几个键在不同游戏版本里可能是 `Vector2` / `Tuple<float,float>` / `bool`。
        /// 写错类型轻则被忽略（用户看到「改了没反应」），重则把数据写坏。
        /// 所以先读现有值看类型，能对上才写；对不上就记一条日志、跳过 ——
        /// **宁可这一项存不下去，也不要把整个事件写坏。**
        /// </summary>
        private static void CommitAdaptive(EditorStudioOverlay overlay, LevelEvent target,
            string key, object value)
        {
            if (target == null || target.info == null || target.info.propertiesInfo == null
                || !target.info.propertiesInfo.ContainsKey(key))
            {
                return;
            }
            ADOFAI.PropertyInfo info = target.info.propertiesInfo[key];
            object current = null;
            try
            {
                current = EditorPropertyPanel.SafeGet<object>(target, info, null);
            }
            catch (Exception)
            {
                current = null;
            }
            if (current == null)
            {
                // 没有现有值就没有类型参照，**不猜**。
                return;
            }

            object converted = null;
            if (current is Vector2)
            {
                if (value is Vector2)
                {
                    converted = value;
                }
                else if (value is Tuple<float, float> t)
                {
                    converted = new Vector2(t.Item1, t.Item2);
                }
            }
            else if (current is Tuple<float, float>)
            {
                if (value is Tuple<float, float>)
                {
                    converted = value;
                }
                else if (value is Vector2 v)
                {
                    converted = new Tuple<float, float>(v.x, v.y);
                }
            }
            else if (current is bool && value is bool)
            {
                converted = value;
            }

            if (converted == null)
            {
                if (adaptiveWarned.Add(key))
                {
                    Main.Logger.Warning("[粒子落盘] " + key + " 类型对不上（事件里是 "
                        + current.GetType().Name + "，想写 " + value.GetType().Name + "），跳过");
                }
                return;
            }

            Commit(overlay, target, key, converted);
        }

        /// <summary>已经提示过类型不符的键，避免每次写回都刷日志。</summary>
        private static readonly System.Collections.Generic.HashSet<string> adaptiveWarned
            = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);

        private static void Commit(EditorStudioOverlay overlay, LevelEvent target,
            string key, object value)
        {
            if (value == null || !target.info.propertiesInfo.ContainsKey(key))
            {
                return;
            }
            try
            {
                ADOFAI.PropertyInfo info = target.info.propertiesInfo[key];
                object current = EditorPropertyPanel.SafeGet<object>(target, info, null);
                if (SameValue(current, value))
                {
                    return;
                }
                overlay.PropertyPanel.Commit(target, key, value);
            }
            catch (Exception exception)
            {
                Main.Logger.Warning("[粒子落盘] " + key + " 写入失败：" + exception.Message);
            }
        }

        /// <summary>
        /// 值相等判断。**浮点必须宽容** —— 面板上写 `0.3f`，事件里存的是十进制
        /// 字面量，读回来可能是 `0.30000001`；严格相等会让每次提交都被当成「变了」。
        /// </summary>
        private static bool SameValue(object a, object b)
        {
            if (a == null || b == null)
            {
                return ReferenceEquals(a, b);
            }
            if (a is float fa && b is float fb)
            {
                return Mathf.Abs(fa - fb) <= 1e-4f * Mathf.Max(1f, Mathf.Abs(fa));
            }
            if (a is int ia && b is int ib)
            {
                return ia == ib;
            }
            if (a is bool ba && b is bool bb)
            {
                return ba == bb;
            }
            if (a is Vector2 va && b is Vector2 vb)
            {
                return (va - vb).sqrMagnitude <= 1e-8f;
            }
            if (a is Tuple<float, float> ta && b is Tuple<float, float> tb)
            {
                return Mathf.Abs(ta.Item1 - tb.Item1) <= 1e-4f
                    && Mathf.Abs(ta.Item2 - tb.Item2) <= 1e-4f;
            }
            return a.Equals(b);
        }

        private static Tuple<float, float> Pair(ParticleSystem.MinMaxCurve curve)
        {
            return new Tuple<float, float>(curve.constantMin, curve.constantMax);
        }

        private static Tuple<float, float> Scale(Tuple<float, float> value, float factor)
        {
            return new Tuple<float, float>(value.Item1 * factor, value.Item2 * factor);
        }
    }
}
