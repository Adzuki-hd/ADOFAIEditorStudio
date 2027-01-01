using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 其它 mod 的界面占用检测：外部界面显示期间，AES 的悬浮球让位隐藏。
    ///
    /// 为什么用反射：AES 必须能独立发布，不能编译期引用 LevelLibrary / CheryTools / Overlayer；
    /// 这里只读它们运行时已经加载的公开（或同版本内部）状态，类型不在时静默视为未占用。
    ///
    /// 为什么不按 Canvas 名字或对象存在来判断：LevelLibrary 的 ProfileBlack / PlayerBox 等画布
    /// 常驻 active（Mods/LevelLibrary/ui_probe.txt 实测），按任意画布存在判会让悬浮球永远不出现。
    /// 所以只认各家自己维护的开关：面板是否打开、模态/过场是否激活、ImGui 是否要出窗。
    ///
    /// 探测规则：成员缺失、读取抛异常一律按“未占用”处理（fail-open），不能因为兼容探测失败
    /// 把入口弄没了；每 2 秒才能重查一次没认到的类型，供后加载的 mod 追上来。
    /// </summary>
    internal static class ModUiGuard
    {
        private const BindingFlags StaticAny = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const float RetryIntervalSeconds = 2f;

        // LevelLibrary：主面板打开/关闭动画期间 _panelOpen 都为 true；构建阶段 _panelOpen 还没置位、
        // Canvas 已经挂出来，所以再补一条私有 _panelCanvas 存活判断。其余是它自己的模态/全屏层开关。
        private static readonly Probe LevelLibrary = new Probe(
            "LevelLibrary",
            "LevelLibrary.PortalUI",
            new string[]
            {
                "IsOpen",
                "AnyModalDialogOpen",
                "EnterTransitionActive",
                "ChatWinVisible",
                "ArkOverlayOpen",
                "NoticeActive",
                "NoticeBoardActive",
                "OnboardActive",
                "ArkLoginCovers"
            },
            "_panelCanvas");

        // CheryTools：Sonnet 框架每帧把“面板或任意模块的 ImGui 浮窗要画”汇总到 IsAnyImGuiWindowOpen。
        // AES 悬浮球走 UnityEngine.Input，不受它的 RDInput 输入隔离阻挡，不主动隐藏会压在面板上抢点击。
        private static readonly Probe CheryTools = new Probe(
            "CheryTools",
            "CheryTools.Sonnet.Framework.SonnetMain",
            null,
            null,
            new string[] { "IsEnabled", "IsAnyImGuiWindowOpen" });

        // Overlayer：独立版当前在 UMM 里被禁用（类型不在运行时，静默跳过）；启用后打开它的 UMM 设置页
        // 时 OnShowGUI 把 IsShowGUI 置 true。它的覆盖层本身是游戏内脚本渲染，不是可交互面板。
        private static readonly Probe Overlayer = new Probe(
            "Overlayer",
            "Overlayer.Main",
            null,
            null,
            new string[] { "IsShowGUI" });

        private static readonly Probe[] Probes = new Probe[] { LevelLibrary, CheryTools, Overlayer };

        private static string lastBlockingOwner;

        /// <summary>
        /// 当前是否被其它 mod 的界面占用：占用返回占用者名字，否则返回 null。
        /// 由悬浮球在“本来该显示”的时机调用；状态变化时写一行日志，方便游戏内核对是哪家在让位。
        /// </summary>
        internal static string CurrentBlocker()
        {
            string owner = null;
            for (int i = 0; i < Probes.Length; i++)
            {
                if (Probes[i].IsBlocking())
                {
                    owner = Probes[i].Owner;
                    break;
                }
            }
            if (!string.Equals(owner, lastBlockingOwner, StringComparison.Ordinal))
            {
                if (owner != null)
                {
                    Log("[AES悬浮球] " + owner + " 的界面正在显示，悬浮球让位隐藏");
                }
                else if (lastBlockingOwner != null)
                {
                    Log("[AES悬浮球] " + lastBlockingOwner + " 的界面已收起，悬浮球恢复显示条件");
                }
                lastBlockingOwner = owner;
            }
            return owner;
        }

        // 卸载 mod 时清掉观察记录；下次加载重新按实际状态记日志。
        internal static void ResetObservation()
        {
            lastBlockingOwner = null;
        }

        private static void Log(string message)
        {
            if (Main.Logger != null)
            {
                Main.Logger.Log(message);
            }
        }

        /// <summary>
        /// 一家 mod 的只读探测器。两种模式：
        /// anyNames 给定时，任一成员为 true 即占用（LevelLibrary 的各种界面状态）；
        /// allNames 给定时，全部成员为 true 才占用（CheryTools 要“已启用且确实有窗”；Overlayer 只有一项）。
        /// 两种都绑定不上时按未占用处理并稍后重试。
        /// </summary>
        private sealed class Probe
        {
            private readonly string[] anyNames;
            private readonly string[] allNames;
            private readonly string canvasFieldName;
            private Signal[] signals;
            private FieldInfo canvasField;
            private float nextLookupAt;
            private bool bindFailureLogged;
            private bool readFailureLogged;

            internal Probe(string owner, string typeName, string[] anyNames, string canvasFieldName, string[] allNames = null)
            {
                Owner = owner;
                TypeName = typeName;
                this.anyNames = anyNames;
                this.allNames = allNames;
                this.canvasFieldName = canvasFieldName;
            }

            internal string Owner { get; private set; }
           
            private string TypeName { get; set; }

            internal bool IsBlocking()
            {
                if (signals == null)
                {
                    float now = Time.unscaledTime;
                    if (now < nextLookupAt)
                    {
                        return false;
                    }
                    nextLookupAt = now + RetryIntervalSeconds;
                    Bind();
                    if (signals == null)
                    {
                        return false;
                    }
                }
                Signal[] bound = signals;
                if (allNames != null)
                {
                    for (int i = 0; i < bound.Length; i++)
                    {
                        bool value;
                        if (!TryRead(bound[i], out value) || !value)
                        {
                            return false;
                        }
                    }
                    return true;
                }
                for (int i = 0; i < bound.Length; i++)
                {
                    bool value;
                    if (TryRead(bound[i], out value) && value)
                    {
                        return true;
                    }
                }
                if (canvasField != null)
                {
                    try
                    {
                        Canvas canvas = canvasField.GetValue(null) as Canvas;
                        if (canvas != null && canvas.enabled && canvas.gameObject.activeInHierarchy)
                        {
                            return true;
                        }
                    }
                    catch (Exception exception)
                    {
                        ReportReadFailure(canvasFieldName, exception);
                    }
                }
                return false;
            }

            private bool TryRead(Signal signal, out bool value)
            {
                value = false;
                try
                {
                    value = signal.Read();
                    return true;
                }
                catch (Exception exception)
                {
                    ReportReadFailure(signal.Name, exception);
                    return false;
                }
            }

            private void ReportReadFailure(string memberName, Exception exception)
            {
                if (readFailureLogged)
                {
                    return;
                }
                readFailureLogged = true;
                Exception root = exception is TargetInvocationException && exception.InnerException != null
                    ? exception.InnerException
                    : exception;
                Log("[AES悬浮球] 兼容探测：读取 " + Owner + "." + memberName + " 失败（按未占用处理）：" + root.Message);
            }

            private void Bind()
            {
                Type type = ResolveType(TypeName);
                if (type == null)
                {
                    return;
                }
                List<Signal> resolved = new List<Signal>();
                List<string> missing = new List<string>();
                string[] names = allNames ?? anyNames;
                if (names != null)
                {
                    for (int i = 0; i < names.Length; i++)
                    {
                        Signal signal = Signal.TryCreate(type, names[i]);
                        if (signal != null)
                        {
                            resolved.Add(signal);
                        }
                        else
                        {
                            missing.Add(names[i]);
                        }
                    }
                }
                FieldInfo field = null;
                if (canvasFieldName != null)
                {
                    try
                    {
                        FieldInfo candidate = type.GetField(canvasFieldName, StaticAny);
                        if (candidate != null && typeof(Canvas).IsAssignableFrom(candidate.FieldType))
                        {
                            field = candidate;
                        }
                    }
                    catch (Exception)
                    {
                    }
                    if (field == null)
                    {
                        missing.Add(canvasFieldName);
                    }
                }
                bool complete = allNames != null ? missing.Count == 0 : (resolved.Count > 0 || field != null);
                if (!complete)
                {
                    if (!bindFailureLogged)
                    {
                        bindFailureLogged = true;
                        Log("[AES悬浮球] 兼容探测：" + Owner + " (" + TypeName + ") 成员对不上，暂不按它隐藏（缺："
                            + string.Join(", ", missing.ToArray()) + "）");
                    }
                    return;
                }
                signals = resolved.ToArray();
                canvasField = field;
                string detail = resolved.Count + (field != null ? "+Canvas" : string.Empty);
                Log("[AES悬浮球] 兼容探测：已绑定 " + Owner + " 的 " + detail + " 项界面状态"
                    + (missing.Count > 0 ? "（本版本缺少：" + string.Join(", ", missing.ToArray()) + "，按未占用处理）" : string.Empty));
            }

            private static Type ResolveType(string typeName)
            {
                try
                {
                    Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
                    for (int i = 0; i < assemblies.Length; i++)
                    {
                        try
                        {
                            Type type = assemblies[i].GetType(typeName, false);
                            if (type != null)
                            {
                                return type;
                            }
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                catch (Exception)
                {
                }
                return null;
            }
        }

        /// <summary>一条无参静态 bool 状态：公开成员直接绑定委托，非公开成员退回反射调用。</summary>
        private sealed class Signal
        {
            private readonly Func<bool> getter;
            private readonly MethodInfo method;

            private Signal(string name, Func<bool> getter, MethodInfo method)
            {
                Name = name;
                this.getter = getter;
                this.method = method;
            }

            internal string Name { get; private set; }

            internal bool Read()
            {
                return getter != null ? getter() : (bool)method.Invoke(null, null);
            }

            internal static Signal TryCreate(Type type, string name)
            {
                try
                {
                    MethodInfo accessor = null;
                    PropertyInfo property = type.GetProperty(name, StaticAny);
                    if (property != null)
                    {
                        if (property.PropertyType != typeof(bool) || property.GetIndexParameters().Length != 0)
                        {
                            return null;
                        }
                        accessor = property.GetGetMethod(true);
                    }
                    else
                    {
                        MethodInfo candidate = type.GetMethod(name, StaticAny, null, Type.EmptyTypes, null);
                        if (candidate != null && candidate.ReturnType == typeof(bool))
                        {
                            accessor = candidate;
                        }
                    }
                    if (accessor == null || !accessor.IsStatic)
                    {
                        return null;
                    }
                    Func<bool> getter = null;
                    if (accessor.IsPublic)
                    {
                        try
                        {
                            getter = Delegate.CreateDelegate(typeof(Func<bool>), accessor, false) as Func<bool>;
                        }
                        catch (Exception)
                        {
                            getter = null;
                        }
                    }
                    return new Signal(name, getter, accessor);
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }
    }
}
