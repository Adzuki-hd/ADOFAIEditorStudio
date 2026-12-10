using System;
using System.Collections.Generic;
using System.Reflection;
using ADOFAI;
using DG.Tweening;
using UnityEngine;

namespace ADOFAIEditorStudio.Preview.Domains
{
    /// <summary>
    /// SetFilterAdvanced 的绝对时间求值器。
    ///
    /// 真正的滤镜组件归游戏所有。这个域只在原生的前景/背景相机上
    /// 创建同样的首趟行为，并在绝对时间轴时刻
    /// 写它们的公开字段。
    /// </summary>
    internal sealed class FilterAdvancedPreviewDomain : IPreviewDomain
    {
        private sealed class AdvancedEvent
        {
            internal double Start;
            internal float Duration;
            internal Ease Ease;
            internal bool Enabled;
            internal bool DisableOthers;
            internal string FilterName;
            internal FilterPlane Plane;
            internal readonly Dictionary<string, object> Properties =
                new Dictionary<string, object>();
        }

        private sealed class FilterTrack
        {
            internal string Name;
            internal FilterPlane Plane;
            internal Type FilterType;
            internal FieldInfo[] Fields;
            /// <summary>
            /// 这条滤镜挂在哪几台相机上。
            ///
            /// **背景平面只有一台**（`BGcam`），和原版逐字相同 —— 见
            /// `EnsureTrack` 里那段说明，不要再往这里塞 `Bgcamstatic`。
            /// </summary>
            internal readonly List<MonoBehaviour> Components = new List<MonoBehaviour>();
            internal readonly List<bool> ComponentAdded = new List<bool>();
            internal bool OriginalEnabled;
            internal readonly Dictionary<string, object> OriginalValues =
                new Dictionary<string, object>();
            internal readonly List<Dictionary<string, object>> ComponentOriginals =
                new List<Dictionary<string, object>>();
            internal readonly List<bool> ComponentOriginalEnabled = new List<bool>();
            internal readonly List<AdvancedEvent> Events = new List<AdvancedEvent>();
        }

        private readonly Dictionary<string, FilterTrack> tracks =
            new Dictionary<string, FilterTrack>(StringComparer.Ordinal);
        private readonly HashSet<string> unsupportedFields =
            new HashSet<string>(StringComparer.Ordinal);

        public string Name
        {
            get { return "FilterAdvanced"; }
        }

        public void Analyze(PreviewTimelineContext context)
        {
            EndSession();
            unsupportedFields.Clear();

            IList<PreviewEventSnapshot> source = context.GetEvents(LevelEventType.SetFilterAdvanced);
            int accepted = 0;
            for (int i = 0; i < source.Count; i++)
            {
                PreviewEventSnapshot levelEvent = source[i];
                string filterName = ReadString(levelEvent, "filter");
                if (string.IsNullOrEmpty(filterName))
                {
                    Main.Logger.Log("[StaticPreview/FilterAdvanced] skipped event without filter name.");
                    continue;
                }

                FilterPlane plane = ReadEnum(levelEvent, "plane", FilterPlane.Foreground);
                FilterTrack track = GetOrCreateTrack(filterName, plane);
                if (track == null)
                {
                    continue;
                }

                AdvancedEvent advancedEvent = new AdvancedEvent
                {
                    Start = context.GetEventStartTime(levelEvent),
                    Duration = context.GetEventDuration(levelEvent),
                    Ease = context.GetEase(levelEvent),
                    Enabled = ReadBool(levelEvent, "enabled", false),
                    DisableOthers = ReadBool(levelEvent, "disableOthers", false),
                    FilterName = filterName,
                    Plane = plane
                };

                // 原生 ffxSetFilterAdvancedPlus 在事件禁用某个滤镜时
                // 不改字段。拖动定位时保持这个行为。
                if (advancedEvent.Enabled)
                {
                    var data = levelEvent.GetData();
                    if (data != null)
                    {
                        foreach (KeyValuePair<string, object> pair in data)
                        {
                            if (!pair.Key.StartsWith("filter_", StringComparison.Ordinal)
                                || !IsPropertyEnabled(levelEvent, pair.Key))
                            {
                                continue;
                            }

                            string fieldName = pair.Key.Substring("filter_".Length);
                            advancedEvent.Properties[fieldName] = pair.Value;
                        }
                    }
                }

                track.Events.Add(advancedEvent);
                accepted++;
            }

            foreach (FilterTrack track in tracks.Values)
            {
                PreviewStableSort.Sort(track.Events, (left, right) => left.Start.CompareTo(right.Start));
            }

            Main.Logger.Log("[StaticPreview/FilterAdvanced] analyzed " + accepted
                + " events; tracks=" + tracks.Count + ".");
        }

        public void Evaluate(PreviewEvaluationFrame frame)
        {
            foreach (FilterTrack track in tracks.Values)
            {
                if (track.Components.Count == 0)
                {
                    continue;
                }

                AdvancedEvent latest = FindLatestEvent(track.Events, frame.Time);
                bool enabled = latest != null && latest.Enabled;
                if (enabled && IsSuppressedByAnotherTrack(track, frame.Time, latest.Start))
                {
                    enabled = false;
                }

                for (int c = 0; c < track.Components.Count; c++)
                {
                    if (track.Components[c] != null)
                    {
                        track.Components[c].enabled = enabled;
                    }
                }
                if (track.Fields == null)
                {
                    continue;
                }

                for (int i = 0; i < track.Fields.Length; i++)
                {
                    FieldInfo field = track.Fields[i];
                    if (!IsSupportedField(field.FieldType))
                    {
                        LogUnsupportedField(track, field);
                        continue;
                    }

                    ApplyField(track, field, frame.Time);
                }

                // 每约一秒打一次 YUV 的实际字段值：证明滤镜有没有被真正启用、
                    // 以及 100/-100 有没有被正确换算成 1/-1。
                if (track.Name == "CameraFilterPack_Color_YUV"
                    && Main.Settings != null && Main.Settings.DecorationProbe
                    && track.Components.Count > 0
                    && Time.frameCount % 60 == 0)
                {
                    FieldInfo u = FindField(track.Fields, "_U");
                    FieldInfo v = FindField(track.Fields, "_V");
                    FieldInfo y = FindField(track.Fields, "_Y");
                    MonoBehaviour probe = track.Components[0];
                    Main.Logger.Log("[FilterProbe] YUV t=" + frame.Time.ToString("F2")
                        + " enabled=" + probe.enabled
                        + " active=" + probe.gameObject.activeInHierarchy
                        + " cameras=" + track.Components.Count
                        + " U=" + (u == null ? "无" : u.GetValue(probe).ToString())
                        + " V=" + (v == null ? "无" : v.GetValue(probe).ToString())
                        + " Y=" + (y == null ? "无" : y.GetValue(probe).ToString()));
                }
            }
        }

        public void EndSession()
        {
            // **重建不是收工。**
            //
            // 全量重建是「先 End()、下一帧再 TryBegin()」，中间那一帧会渲染。
            // 而下面这段会把滤镜的字段值写回原值、把临时加上的组件删掉 ——
            // 也就是**整屏滤镜效果消失一帧再回来**，对光敏用户就是一次闪烁。
            // 重建时保持现状，下一帧 `Analyze` 自己会先调 `EndSession()`
            // （那时 `EndingForRebuild` 已复位）再重建，还原和重建在同一帧里完成，
            // 中间没有渲染帧。
            if (PreviewEvaluationEngine.EndingForRebuild)
            {
                return;
            }

            foreach (FilterTrack track in tracks.Values)
            {
                for (int c = 0; c < track.Components.Count; c++)
                {
                    MonoBehaviour component = track.Components[c];
                    if (component == null)
                    {
                        continue;
                    }

                    Dictionary<string, object> originals = c < track.ComponentOriginals.Count
                        ? track.ComponentOriginals[c]
                        : track.OriginalValues;
                    foreach (KeyValuePair<string, object> pair in originals)
                    {
                        FieldInfo field = FindField(track.Fields, pair.Key);
                        if (field == null)
                        {
                            continue;
                        }

                        try
                        {
                            field.SetValue(component, pair.Value);
                        }
                        catch (Exception exception)
                        {
                            Main.Logger.Error("[StaticPreview/FilterAdvanced] failed to restore "
                                + track.Name + "." + pair.Key + ": " + exception.Message);
                        }
                    }

                    bool added = c < track.ComponentAdded.Count && track.ComponentAdded[c];
                    if (added)
                    {
                        try
                        {
                            UnityEngine.Object.DestroyImmediate(component);
                        }
                        catch (Exception exception)
                        {
                            Main.Logger.Error("[StaticPreview/FilterAdvanced] failed to destroy "
                                + track.Name + ": " + exception.Message);
                        }
                    }
                    else
                    {
                        component.enabled = c < track.ComponentOriginalEnabled.Count
                            ? track.ComponentOriginalEnabled[c]
                            : track.OriginalEnabled;
                    }
                }
            }

            tracks.Clear();
        }

        private FilterTrack GetOrCreateTrack(string filterName, FilterPlane plane)
        {
            string key = ((int)plane).ToString() + ":" + filterName;
            FilterTrack existing;
            if (tracks.TryGetValue(key, out existing))
            {
                return existing;
            }

            Type filterType = ResolveFilterType(filterName);
            if (filterType == null)
            {
                Main.Logger.Log("[StaticPreview/FilterAdvanced] type not found: " + filterName);
                return null;
            }

            if (!typeof(MonoBehaviour).IsAssignableFrom(filterType))
            {
                Main.Logger.Log("[StaticPreview/FilterAdvanced] type is not a behaviour: "
                    + filterName);
                return null;
            }

            FilterTrack track = new FilterTrack
            {
                Name = filterName,
                Plane = plane,
                FilterType = filterType,
                Fields = filterType.GetFields(BindingFlags.Instance | BindingFlags.Public)
            };

            // 前景只挂主相机；背景两台都要挂（BGcam 画移动背景，
            // Bgcamstatic 画静态背景，编辑器里看到的那层是哪台不确定）。
            List<Camera> cameras = new List<Camera>();
            Camera mainCamera = GetPlaneCamera(FilterPlane.Foreground);
            if (plane == FilterPlane.Foreground)
            {
                if (mainCamera != null)
                {
                    cameras.Add(mainCamera);
                }
            }
            else
            {
                // **背景滤镜只挂 BGcam，和原版逐字相同。**
                //
                // 原版 ffxSetFilterAdvancedPlus:85-89：
                //     case FilterPlane.Foreground: value = scrCamera.instance.camobj; break;
                //     case FilterPlane.Background: value = scrCamera.instance.BGcam;  break;
                // Background 平面只有一台，没有 `Bgcamstatic`。
                //
                // **以前这里多挂了一台 Bgcamstatic**，注释理由是「编辑器里
                // 看到的那层静态背景是它画的，只挂一台会看不到染色」。那个
                // 补偿对 YUV 那类「整体染色」的滤镜是对的，但它把「编辑器里
                // 能看见」和「和原版一致」当成了同一件事：
                //
                // 对 Atmosphere_Rain 这种**依赖相机画面内容**的滤镜，多挂一台
                // 反而制造了原版没有的效果 —— 雨叠在**有内容**的静态背景层上
                // 就明显可见，而原版只挂在 BGcam（画移动背景层，本谱 bgImage
                // 为空、showDefaultBGTile 关闭，那层几乎是空的），Blit 一块空
                // 画面出来，观感极淡。用户报的「1436 格氛围雨原版看不见、
                // AES 看得见」就是这个。
                //
                // 画面保真优先：先回到原版的一台，两边至少一致。
                // YUV 那类之后会退化（原版同样看不见），那是另一件事，
                // 不能靠「多挂一台」来绕 —— 正确做法是先测出编辑器里背景
                // 最终由哪台相机合成，再决定挂谁。
                scrCamera scr = scrCamera.instance;
                if (scr != null && scr.BGcam != null)
                {
                    cameras.Add(scr.BGcam);
                }
            }

            if (cameras.Count == 0)
            {
                Main.Logger.Log("[StaticPreview/FilterAdvanced] camera not found for plane "
                    + plane + ": " + filterName);
                return null;
            }

            for (int c = 0; c < cameras.Count; c++)
            {
                Camera camera = cameras[c];
                Component component = camera.gameObject.GetComponent(filterType);
                bool added = false;
                if (component == null)
                {
                    try
                    {
                        component = camera.gameObject.AddComponent(filterType);
                        added = component != null;
                    }
                    catch (Exception exception)
                    {
                        Main.Logger.Error("[StaticPreview/FilterAdvanced] AddComponent failed for "
                            + filterName + " on " + camera.name + ": " + exception.Message);
                        continue;
                    }
                }

                MonoBehaviour behaviour = component as MonoBehaviour;
                if (behaviour == null)
                {
                    continue;
                }

                // **补调一次 `Start()`。**
                //
                // CameraFilterPack 这一族滤镜的着色器只在 `Start()` 里赋值：
                //
                //     public Shader SCShader;                      // 字段默认 null
                //     private void Start() {
                //         SCShader = Shader.Find("CameraFilterPack/…");
                //     }
                //     private void OnRenderImage(src, dst) {
                //         if (SCShader != null) { …滤镜… }
                //         else                  { Graphics.Blit(src, dst); }  // 原样放过
                //     }
                //
                // 而 Unity **只在组件第一次启用时才调 `Start()`**。
                // 我们是 `AddComponent` 出来之后立刻 `enabled = false`，
                // 于是 `Start()` 一次都不会跑，`SCShader` 恒为 null ——
                // 字段值全写对了、组件也 enabled，画面就是一点效果没有。
                //
                // 实测（One Way Street，179 格 TV_WideScreenHorizontal）：
                //     t=0.00 ~ t=59.62  enabled=False  SCShader=null
                //     t=65.59           enabled=True   SCShader=CameraFilterPack/…
                // 前一段 `Size` 已经是 0.52（值对），画面完全没有宽比效果。
                //
                // 不能改成「先 enabled=true 再等一帧」——那会让滤镜提前生效一帧。
                // 反射直接调 `Start()` 是幂等的（只是 `Shader.Find` 赋值），
                // 而且不必猜「类名 → shader 名」的规律（`CameraFilterPack_3D_Anomaly`
                // / `Lut_2_Lut` 这些并不符合 `CameraFilterPack/` + 去前缀）。
                EnsureFilterInitialized(component, filterType);

                track.Components.Add(behaviour);
                track.ComponentAdded.Add(added);
                track.ComponentOriginalEnabled.Add(behaviour.enabled);
                if (added)
                {
                    behaviour.enabled = false;
                }

                Dictionary<string, object> originals = new Dictionary<string, object>();
                for (int i = 0; i < track.Fields.Length; i++)
                {
                    FieldInfo field = track.Fields[i];
                    if (!IsSupportedField(field.FieldType))
                    {
                        continue;
                    }
                    try
                    {
                        originals[field.Name] = field.GetValue(component);
                        if (c == 0)
                        {
                            track.OriginalValues[field.Name] = originals[field.Name];
                        }
                    }
                    catch (Exception exception)
                    {
                        Main.Logger.Error("[StaticPreview/FilterAdvanced] failed to snapshot "
                            + filterName + "." + field.Name + ": " + exception.Message);
                    }
                }
                track.ComponentOriginals.Add(originals);

                Main.Logger.Log("[StaticPreview/FilterAdvanced] track " + filterName
                    + " plane=" + plane
                    + " camera=" + camera.name
                    + " active=" + camera.gameObject.activeInHierarchy
                    + " enabled=" + camera.enabled
                    + " added=" + added);
            }

            if (track.Components.Count == 0)
            {
                return null;
            }

            track.OriginalEnabled = track.ComponentOriginalEnabled[0];

            tracks.Add(key, track);
            return track;
        }

        /// <summary>
        /// 一个字段在 `time` 时刻该是什么值。
        ///
        /// **淡入起点必须照抄原版的 `flag` 规则，不能拿「上一条事件的值」代替。**
        ///
        /// 原版 `ffxSetFilterAdvancedPlus.StartEffect`（:160、:177、:200、:216）：
        ///
        ///     bool flag  = initializedFilters[targetObject].Contains(filterName);
        ///     bool flag2 = monoBehaviour.enabled;
        ///     ...
        ///     num3      = (flag ? num2 : 0f);                 // 目标值
        ///     currValue = ((flag &amp; flag2) ? num2 : 0f);         // 淡入起点
        ///
        /// `flag` 是「这条滤镜在这台相机上**之前触发过任何事件**」
        /// （`initializedFilters[...].Add(filterName)` 在每条事件的末尾都会执行，
        /// 不管 `enableFilter` 是真是假）。`flag2` 是「当前事件开始那一刻
        /// 组件是否启用」，而每条事件结束都会写 `enabled = enableFilter`，
        /// 所以那一刻的状态就是**上一条事件**的启用标志。
        ///
        /// 两条合起来的意思是：
        ///
        ///   · 从来没触发过（flag=false）→ 所有字段从 0 淡入；
        ///   · 触发过但组件当时关着（flag &amp;&amp; !flag2）→ 也是从 0 淡入；
        ///   · 触发过且组件当时开着 → 接着组件上的当前值。
        ///
        /// 本谱 1436 格的 `Atmosphere_Rain_Pro` 是第一次启用（flag=false），
        /// 原版 16 拍从 0 淡到目标值 —— 而预览原来用的是组件的默认字段值
        /// （Fade=1、Intensity=0.5、Size=1.5…），一开始就比原版亮得多。
        /// 取证见 `AES预览偏差取证-2026-11-22.md` 的 Bug 2。
        /// </summary>
        private void ApplyField(FilterTrack track, FieldInfo field, double time)
        {
            // 原版是**每个启用事件都会遍历所有字段**，不管那条事件的
            // filterProperties 里写没写它 —— 没写的字段用「当前值或 0」
            // 驱动（见下面 num2 那段）。所以这里要找的是
            // 「最后一条**启用**且已经开始的事件」，不是「最后一条写过
            // 这个字段的事件」。
            int enabledIndex = -1;
            for (int i = 0; i < track.Events.Count; i++)
            {
                AdvancedEvent candidate = track.Events[i];
                if (candidate.Start > time)
                {
                    break;
                }
                if (candidate.Enabled)
                {
                    enabledIndex = i;
                }
            }

            if (enabledIndex < 0)
            {
                // 还没有任何启用的触发：字段保持加载时的值。
                // 禁用事件在原生里完全不碰字段（`if (!enableFilter) { ...kill tween... }`）。
                object untouched;
                if (track.OriginalValues.TryGetValue(field.Name, out untouched))
                {
                    SetField(track, field, untouched);
                }
                return;
            }

            AdvancedEvent currentEvent = track.Events[enabledIndex];

            // `flag`：这次触发之前，这条滤镜在这台相机上有没有被触发过。
            // 事件已按 Start 排好，所以就是「不是第一条事件」。
            bool initialized = enabledIndex > 0;

            // `flag2`：当前事件开始那一刻组件是否启用 —— 就是**上一条事件**
            // 的启用标志（每条事件末尾都写 `enabled = enableFilter`）。
            bool wasEnabled = enabledIndex > 0
                ? track.Events[enabledIndex - 1].Enabled
                : track.OriginalEnabled;

            // `num2`：那一刻组件上这个字段的值。
            //
            // 在纯函数里它等于「上一次启用留下的终值」：上一次启用如果写了
            // 这个字段，就是那个值；没写就是 `flag ? num2 : 0` 一路回推，
            // 最终落到「第一次启用把它归零」或「从没启用过 → 加载时的值」。
            object settled = SettledValue(track, field, enabledIndex);

            // 目标值：事件写了就用它的值；没写时 `flag ? num2 : 0`。
            object toValue = null;
            object rawValue;
            if (currentEvent.Properties.TryGetValue(field.Name, out rawValue))
            {
                if (!TryConvertProperty(rawValue, field.FieldType, field.Name, out toValue))
                {
                    return;
                }
            }
            else
            {
                toValue = initialized ? settled : DefaultValueFor(field.FieldType);
            }

            // 淡入起点：`(flag &amp;&amp; flag2) ? num2 : 0`。
            object fromValue = (initialized && wasEnabled)
                ? settled
                : DefaultValueFor(field.FieldType);

            // 时间全程用 `double` 算比例，只在最后收成 `float`。
            // 途中 `(float)currentEvent.Start` 会把起点截小一截，
            // 于是「刚开始那一帧」的进度不是 0 而是极小的正数 ——
            // Flash 那类没有终点短路的缓动会把它放大成可见的错位。
            float ratio = currentEvent.Duration <= 0f
                ? 1f
                : (float)Mathf.Clamp01((float)((time - currentEvent.Start) / currentEvent.Duration));
            float eased = PreviewEase.EasedValue(0f, 1f, ratio, currentEvent.Ease);
            SetField(track, field, Interpolate(fromValue, toValue, field.FieldType, eased));
        }

        /// <summary>
        /// 第 `enabledIndex` 条启用事件开始时，这个字段在组件上的值。
        ///
        /// 三种情况，和 `ffxSetFilterAdvancedPlus` 逐条对应：
        ///   · 之前没有任何启用事件 → 加载时的值（`OriginalValues`）；
        ///   · 之前有启用事件且写过这个字段 → 那个事件的终值；
        ///   · 之前有启用事件但没写过 → **0**（第一次启用时
        ///     `num3 = flag ? num2 : 0f` 把它归零了，之后一直沿用它）。
        /// </summary>
        private static object SettledValue(FilterTrack track, FieldInfo field, int enabledIndex)
        {
            int previousEnabled = -1;
            for (int i = enabledIndex - 1; i >= 0; i--)
            {
                if (track.Events[i].Enabled)
                {
                    previousEnabled = i;
                    break;
                }
            }

            if (previousEnabled < 0)
            {
                object original;
                return track.OriginalValues.TryGetValue(field.Name, out original)
                    ? original
                    : DefaultValueFor(field.FieldType);
            }

            for (int i = previousEnabled; i >= 0; i--)
            {
                AdvancedEvent candidate = track.Events[i];
                if (!candidate.Enabled)
                {
                    continue;
                }

                object previousRaw;
                if (!candidate.Properties.TryGetValue(field.Name, out previousRaw))
                {
                    continue;
                }

                object converted;
                if (TryConvertProperty(previousRaw, field.FieldType, field.Name, out converted))
                {
                    return converted;
                }
            }

            return DefaultValueFor(field.FieldType);
        }

        /// <summary>
        /// 原版在 `flag == false` 时用的「零值」。
        ///
        /// 逐字段类型各一个：float/int 是 0，`Color` 是 `Color.white`，
        /// `Vector2` 是 `Vector2.zero` —— 和 `ffxSetFilterAdvancedPlus`
        /// 里那三个分支的 `: 0f` / `: Color.white` / `: Vector2.zero` 一致。
        /// </summary>
        private static object DefaultValueFor(Type type)
        {
            if (type == typeof(float))
            {
                return 0f;
            }
            if (type == typeof(int))
            {
                return 0;
            }
            if (type == typeof(Color))
            {
                return Color.white;
            }
            if (type == typeof(Vector2))
            {
                return Vector2.zero;
            }
            return null;
        }

        private void SetField(FilterTrack track, FieldInfo field, object value)
        {
            if (value == null)
            {
                return;
            }

            try
            {
                for (int c = 0; c < track.Components.Count; c++)
                {
                    if (track.Components[c] != null)
                    {
                        field.SetValue(track.Components[c], value);
                    }
                }
            }
            catch (Exception exception)
            {
                Main.Logger.Error("[StaticPreview/FilterAdvanced] failed to set "
                    + track.Name + "." + field.Name + ": " + exception.Message);
            }
        }

        /// <summary>
        /// 补调一次组件的 `Start()`，让它在被 `enabled = false` 冻住之前
        /// 先把着色器拿到手。
        ///
        /// 背景：CameraFilterPack 这一族的 `SCShader` 只在 `Start()` 里
        /// `Shader.Find(...)` 赋值，而 Unity 只在组件**第一次启用**时
        /// 调一次 `Start()`。我们 `AddComponent` 之后马上把 enabled 关掉，
        /// `Start()` 就永远不跑，`SCShader` 恒 null —— `OnRenderImage`
        /// 每帧走 else 分支原样放过，滤镜「存在但毫无效果」。
        ///
        /// 为什么用反射调 `Start()` 而不是自己算 shader 名：
        /// `CameraFilterPack_3D_Anomaly` / `CameraFilterPack_Lut_2_Lut`
        /// 这些的名字和 `Shader.Find` 里的字符串并不构成统一规律
        /// （有的根本没有 `Shader.Find`），自己映射会在别的谱面上错。
        ///
        /// `Start()` 是幂等的（只做一次 `Shader.Find` 赋值），
        /// 对已经有着色器的组件再调一次没有副作用。
        ///
        /// 找不到 `Start` 方法时静默跳过：有些滤镜用别的初始化方式，
        /// 那些本来就正常。
        /// </summary>
        private static void EnsureFilterInitialized(Component component, Type filterType)
        {
            if (component == null || filterType == null)
            {
                return;
            }

            try
            {
                MethodInfo start = filterType.GetMethod("Start",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null, Type.EmptyTypes, null);
                if (start == null || start.GetParameters().Length != 0)
                {
                    return;
                }

                // 基类 `MonoBehaviour.Start` 不存在，所以不需要判 DeclaringType ——
                // 拿到了就是滤镜自己的（或它自己继承链上写的）那个。
                start.Invoke(component, null);
            }
            catch (Exception exception)
            {
                // 单个滤镜初始化失败不该让整个域失效。
                Main.Logger.Log("[StaticPreview/FilterAdvanced] Start() invoke failed for "
                    + filterType.Name + ": " + exception.Message);
            }
        }

        /// <summary>
        /// 这条滤镜是不是被另一条 `disableOthers` 事件压住了。
        ///
        /// **时间参数必须是 `double`，不能图省事收成 `float`。**
        ///
        /// 事件的 `Start` 是 `double`（由格入场时间递推算出来的），而同格的
        /// 多条事件共享同一个 `Start`。一旦在调用处 `(float)latest.Start`，
        /// 同一个时刻会被分别截成两个不同的值：
        ///
        ///     52.8 as double = 52.799999999999997
        ///     52.8 as float  = 52.79999923706055   ← 更小
        ///
        /// 于是 `candidate.Start > ownStart` 把「同一时刻」判成了「之后」，
        /// 同格那条 `disableOthers` 事件就把本条压掉了。
        ///
        /// 实测（One Way Street 179 格）：`TV_WideScreenHorizontal`
        /// （start 52.800, enabled=true）被同格的
        /// `AAA_SuperComputer`（start 52.800, disableOthers=true, enabled=false）
        /// 压制，画面完全没有宽比效果 —— 而原版两条同刻、后者不该压前者。
        ///
        /// 全用 `double` 时两条严格相等，`>` 不成立，误压消失。
        /// </summary>
        private bool IsSuppressedByAnotherTrack(FilterTrack target, double time, double ownStart)
        {
            foreach (FilterTrack other in tracks.Values)
            {
                if (other == target || other.Plane != target.Plane)
                {
                    continue;
                }

                for (int i = 0; i < other.Events.Count; i++)
                {
                    AdvancedEvent candidate = other.Events[i];
                    if (candidate.Start > time)
                    {
                        break;
                    }

                    if (candidate.DisableOthers && candidate.Start > ownStart)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void LogUnsupportedField(FilterTrack track, FieldInfo field)
        {
            string key = track.Name + "." + field.Name;
            if (unsupportedFields.Add(key))
            {
                Main.Logger.Log("[StaticPreview/FilterAdvanced] skipped unsupported field "
                    + key + " (" + field.FieldType.Name + ").");
            }
        }

        private static AdvancedEvent FindLatestEvent(List<AdvancedEvent> source, double time)
        {
            AdvancedEvent latest = null;
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i].Start > time)
                {
                    break;
                }

                latest = source[i];
            }

            return latest;
        }

        private static FieldInfo FindField(FieldInfo[] fields, string name)
        {
            if (fields == null)
            {
                return null;
            }

            for (int i = 0; i < fields.Length; i++)
            {
                if (fields[i].Name == name)
                {
                    return fields[i];
                }
            }

            return null;
        }

        private static object Interpolate(object fromValue, object toValue, Type type, float eased)
        {
            if (type == typeof(float))
            {
                return Mathf.LerpUnclamped((float)fromValue, (float)toValue, eased);
            }

            if (type == typeof(int))
            {
                return Mathf.RoundToInt(Mathf.LerpUnclamped((int)fromValue, (int)toValue, eased));
            }

            if (type == typeof(Color))
            {
                return Color.LerpUnclamped((Color)fromValue, (Color)toValue, eased);
            }

            if (type == typeof(Vector2))
            {
                return Vector2.LerpUnclamped((Vector2)fromValue, (Vector2)toValue, eased);
            }

            return toValue;
        }

        private static bool TryConvertProperty(object raw, Type type, string fieldName,
            out object value)
        {
            value = null;
            if (raw == null)
            {
                return false;
            }

            try
            {
                float multiplier = RDEditorUtils.UnitMultiplier(
                    RDEditorUtils.FilterFieldToUnit(
                        RDEditorUtils.TypeToPropertyType(type), fieldName));

                if (type == typeof(float))
                {
                    value = Convert.ToSingle(raw) / multiplier;
                    return true;
                }

                if (type == typeof(int))
                {
                    value = Mathf.RoundToInt(Convert.ToSingle(raw) / multiplier);
                    return true;
                }

                if (type == typeof(Color))
                {
                    if (raw is Color)
                    {
                        value = raw;
                        return true;
                    }

                    string hex = raw as string;
                    Color color;
                    if (!string.IsNullOrEmpty(hex)
                        && ColorUtility.TryParseHtmlString(
                            hex.StartsWith("#", StringComparison.Ordinal) ? hex : "#" + hex,
                            out color))
                    {
                        value = color;
                        return true;
                    }

                    return false;
                }

                if (type == typeof(Vector2))
                {
                    if (raw is Vector2)
                    {
                        value = raw;
                        return true;
                    }

                    Tuple<float, float> tuple = raw as Tuple<float, float>;
                    if (tuple != null)
                    {
                        value = new Vector2(tuple.Item1, tuple.Item2);
                        return true;
                    }

                    System.Collections.IList list = raw as System.Collections.IList;
                    if (list != null && list.Count >= 2)
                    {
                        value = new Vector2(Convert.ToSingle(list[0]), Convert.ToSingle(list[1]));
                        return true;
                    }
                }
            }
            catch
            {
                // 未知的滤镜数据不该让整个预览域失效。
            }

            return false;
        }

        private static bool IsSupportedField(Type type)
        {
            return type == typeof(float) || type == typeof(int)
                || type == typeof(Color) || type == typeof(Vector2);
        }

        private static Type ResolveFilterType(string filterName)
        {
            Type type = Type.GetType(filterName + ", Assembly-CSharp-firstpass");
            if (type != null)
            {
                return type;
            }

            try
            {
                Assembly assembly = Assembly.Load("Assembly-CSharp-firstpass");
                return assembly == null ? null : assembly.GetType(filterName);
            }
            catch
            {
                return null;
            }
        }

        private static Camera GetPlaneCamera(FilterPlane plane)
        {
            scrCamera camera = scrCamera.instance;
            if (camera == null)
            {
                return null;
            }

            return plane == FilterPlane.Background ? camera.BGcam : camera.camobj;
        }

        private static string ReadString(PreviewEventSnapshot levelEvent, string key)
        {
            object value;
            if (levelEvent == null || levelEvent.GetData() == null
                || !levelEvent.GetData().TryGetValue(key, out value) || value == null)
            {
                return null;
            }

            return value as string ?? value.ToString();
        }

        private static bool ReadBool(PreviewEventSnapshot levelEvent, string key, bool fallback)
        {
            object value;
            if (levelEvent == null || levelEvent.GetData() == null
                || !levelEvent.GetData().TryGetValue(key, out value) || value == null)
            {
                return fallback;
            }

            try
            {
                return Convert.ToBoolean(value);
            }
            catch
            {
                return fallback;
            }
        }

        private static T ReadEnum<T>(PreviewEventSnapshot levelEvent, string key, T fallback)
            where T : struct
        {
            object value;
            if (levelEvent == null || levelEvent.GetData() == null
                || !levelEvent.GetData().TryGetValue(key, out value) || value == null)
            {
                return fallback;
            }

            if (value is T)
            {
                return (T)value;
            }

            try
            {
                if (value is string)
                {
                    T parsed;
                    if (Enum.TryParse((string)value, true, out parsed))
                    {
                        return parsed;
                    }
                }

                return (T)Enum.ToObject(typeof(T), Convert.ToInt32(value));
            }
            catch
            {
                return fallback;
            }
        }

        private static bool IsPropertyEnabled(PreviewEventSnapshot levelEvent, string key)
        {
            if (levelEvent == null)
            {
                return true;
            }

            return levelEvent.IsPropertyEnabled(key);
        }
    }
}
