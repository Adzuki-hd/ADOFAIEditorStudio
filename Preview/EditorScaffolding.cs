using System;
using System.Collections.Generic;
using System.Reflection;
using DG.Tweening;
using UnityEngine;

namespace ADOFAIEditorStudio.Preview
{
    /// <summary>
    /// **预览期间必须每帧压住（或抬起）的编辑器专属元素，统一落点。**
    ///
    /// ## 为什么需要这个类
    ///
    /// 预览跑在编辑器的 `scnEditor` 场景里，而原版有一整套「只在编辑器里存在」
    /// 的东西：格子连接线、粒子 gizmo、选中框、命中框、变换手柄、轴心十字。
    /// 它们在原版播放时全都不画，但预览里会露出来 —— 看着就是「预览里多了
    /// 一堆编辑辅助」。
    ///
    /// 以前这些东西散在 `PreviewEvaluationEngine` 的几个私有方法里，
    /// 每发现一个就补一个 if。而**这份清单是无界的**（原版在编辑器里藏了
    /// 什么，只能靠碰谱面发现），散着放就没法回答「这条压了吗」。
    ///
    /// ## 两条纪律
    ///
    /// 1. **必须每帧做，不能只做一次。** 原生组件跑在我们之后，会把值改回来：
    ///    `scrParticleDecoration.Update` 每帧 `gizmo.SetActive(isEditingLevel)`，
    ///    `DecoTransformGizmoHolder.LateUpdate` 每帧 `UpdateGizmosVisibility()`。
    ///    所以入口在 `LateUpdate`（见 `Tick`），不是 `Evaluate`。
    /// 2. **关工作台时必须还原。** 这些属于原生编辑器，作者还要用 ——
    ///    压下去不收，用户就再也看不见格子连接线了。
    ///
    /// 项目里踩过三次「原生组件在同帧之后运行，会覆盖你写的值」：`scrRing`、
    /// 行星尾焰、粒子 gizmo。加新项之前先默认它会复发。
    /// </summary>
    internal static class EditorScaffolding
    {
        // ------------------------------------------------------------ 会话生命周期

        private static bool active;

        /// <summary>会话开始：记下这一轮要压什么。</summary>
        internal static void Begin()
        {
            active = true;
            gizmoCacheDirty = true;
        }

        /// <summary>会话结束：把压下去的东西全部还原。</summary>
        internal static void End()
        {
            active = false;
            ReleaseFloorConnectors();
            ReleaseDecorationGizmos();
            particleGizmos = null;
            particleGizmoCacheCount = -1;
            gizmoCacheDirty = true;
        }

        /// <summary>
        /// 由 `EditorStudioOverlay.LateUpdate` 每帧调一次。
        ///
        /// **必须在 LateUpdate**：原生组件在本帧稍后运行，会把求值阶段
        /// 压下去的东西重新点亮。LateUpdate 排在所有 Update 之后、渲染之前。
        /// </summary>
        internal static void Tick()
        {
            if (!active)
            {
                return;
            }

            SuppressFloorConnectors(scnEditor.instance);
            SuppressParticleGizmos();
            SuppressDecorationGizmos();
            SuppressFloorSelectionHighlight(scnEditor.instance);
        }

        /// <summary>
        /// 压住「编辑器选中格的高亮补间」。
        ///
        /// 选中一格时原生 `scnEditor.ShowSelectedColor` 会起一条**循环 yoyo
        /// tween**（id = `selectedColorTween`，`isIndependentUpdate`），每帧改写
        /// `floorRenderer.color`。而这一格同时被颜色域接管 —— 两个写入者打同一格，
        /// 表现就是「选中的那几格一直在闪 / 卡在别的颜色」。
        ///
        /// 2026-12-07 实测：622 格里恰好 1 格（floor 101，当前选中格）每帧被改，
        /// 颜色从 0.389 一路漂到 0.523 再回落 —— 就是这条 tween 的 yoyo 周期。
        ///
        /// 预览要的是「播放级画面」，原版播放没有选中高亮，所以这里杀 tween，
        /// 并把取消选中的颜色写回去（`SetColor` 会同时写 `deselectedColor`，
        /// 那正是颜色域写过的值）。选中框属于编辑器反馈，不在压制范围内。
        /// </summary>
        private static void SuppressFloorSelectionHighlight(scnEditor editor)
        {
            if (editor == null || !DOTween.IsTweening("selectedColorTween"))
            {
                return;
            }

            // **只杀 tween，不在这里写回颜色。**
            //
            // 曾经顺手 `SetColor(floorRenderer.deselectedColor)` 想让当帧就恢复，
            // 但那一步在「烘焙刚重置过格子」的时机上会拿到**尚未重新上色的
            // 初值（白色）**写回去 —— 用户看到的就是「轨道整段变白」。
            // 现在只杀 tween：颜色域下一次求值会发现渲染值和它的缓存不一致
            // （它已经带这层校验），当场重写正确颜色，最多迟一帧。
            DOTween.Kill("selectedColorTween");
        }

        // ------------------------------------------------------------ 格子连接线

        // `scnEditor` 的"格子连接线"是私有字段，拿一次缓存住。
        private static FieldInfo floorConnectorsField;

        /// <summary>
        /// 隐藏编辑器的「格子连接线」。
        ///
        /// 位置轨道把轨道偏移之后，编辑区会画一条滚动虚线，从格子连到
        /// 偏移后的落点 —— 那是给作者对齐用的引导线，**原版播放时不存在**
        /// （播放走 `scnGame`，那边根本没有 `scnEditor`）。
        ///
        /// 必须每帧压：编辑器在编辑时会反复重建这些连线对象，
        /// 一次性的隐藏会被下一次重建覆盖掉。
        /// </summary>
        private static void SuppressFloorConnectors(scnEditor editor)
        {
            if (editor == null)
            {
                return;
            }

            if (floorConnectorsField == null)
            {
                floorConnectorsField = typeof(scnEditor).GetField(
                    "floorConnectors", BindingFlags.Instance | BindingFlags.NonPublic);
                if (floorConnectorsField == null)
                {
                    return;
                }
            }

            try
            {
                GameObject connectors = floorConnectorsField.GetValue(editor) as GameObject;
                if (connectors != null && connectors.activeSelf)
                {
                    connectors.SetActive(false);
                }
            }
            catch (Exception)
            {
                // 场景切换期间编辑器单例可能失效；下一帧再来。
            }
        }

        /// <summary>
        /// 关工作台时把格子连接线还回去。
        ///
        /// 它属于原生编辑器：用户在编辑器里改位置轨道时，那几条虚线
        /// 是有用的引导。预览结束后不该替作者把它永久关掉。
        /// </summary>
        private static void ReleaseFloorConnectors()
        {
            if (floorConnectorsField == null)
            {
                return;
            }

            try
            {
                scnEditor editor = scnEditor.instance;
                GameObject connectors = editor == null
                    ? null
                    : floorConnectorsField.GetValue(editor) as GameObject;
                if (connectors != null && !connectors.activeSelf)
                {
                    connectors.SetActive(true);
                }
            }
            catch (Exception)
            {
                // 编辑器可能已经销毁（关卡关了），那就没什么要还原的。
            }
        }

        // ------------------------------------------------------------ 粒子 gizmo

        // 粒子发射器在编辑器里的那个图标。列表缓存一份：
        // 这谱有 800 多个装饰物，每帧全量扫一遍不值当。
        private static List<GameObject> particleGizmos;
        private static int particleGizmoCacheCount = -1;

        /// <summary>
        /// 隐藏粒子发射器在编辑器里显示的图标。
        ///
        /// 原生 `scrParticleDecoration.Update` 里是：
        ///
        ///     if (ADOBase.isLevelEditor && gizmo != null)
        ///         gizmo.SetActive(ADOBase.isEditingLevel);
        ///
        /// 那是给作者在编辑器里看见、并且能选中发射器用的**编辑辅助**，
        /// 不属于关卡内容 —— 原版播放时不会有它。
        /// </summary>
        private static void SuppressParticleGizmos()
        {
            scrDecorationManager manager = scrDecorationManager.instance;
            List<scrDecoration> all = manager == null ? null : manager.allDecorations;
            if (all == null)
            {
                return;
            }

            if (particleGizmos == null || particleGizmoCacheCount != all.Count)
            {
                particleGizmoCacheCount = all.Count;
                if (particleGizmos == null)
                {
                    particleGizmos = new List<GameObject>();
                }
                particleGizmos.Clear();
                for (int i = 0; i < all.Count; i++)
                {
                    scrParticleDecoration particle = all[i] as scrParticleDecoration;
                    if (particle != null && particle.gizmo != null)
                    {
                        particleGizmos.Add(particle.gizmo);
                    }
                }
            }

            for (int i = 0; i < particleGizmos.Count; i++)
            {
                GameObject gizmo = particleGizmos[i];
                if (gizmo != null && gizmo.activeSelf)
                {
                    gizmo.SetActive(false);
                }
            }
        }

        // ------------------------------------------------------------ 装饰物变换手柄 / 轴心十字

        // 这两个对象挂在 `scnEditor` 上，但都是原生公开字段，直接缓存引用。
        private static GameObject decorationGizmoRoot;
        private static GameObject decorationPivotRoot;
        private static bool decorationGizmoCacheDone;

        // **压之前各自是不是开着。**
        //
        // 关掉根对象有个副作用要记住：根对象的 `LateUpdate` 也会停 ——
        // `DecoTransformGizmoHolder.LateUpdate` 正是每帧按条件重算显隐的
        // 那个人。所以「退出预览时无脑 SetActive(true)」是错的（没选中时
        // 也会亮一圈手柄），而「不管它」更糟（原生再也不会重算，手柄永久
        // 卡在灭的状态）。唯一对的还原是**把开着的那个真的还成开着**，
        // 让原生下一帧按它自己的条件重新算一遍。
        private static bool decorationGizmoWasActive;
        private static bool decorationPivotWasActive;

        /// <summary>装饰物的变换手柄与轴心十字要重建缓存。</summary>
        internal static void InvalidateGizmoCache()
        {
            gizmoCacheDirty = true;
        }

        private static bool gizmoCacheDirty = true;

        /// <summary>
        /// 压住装饰物的**变换手柄**（缩放手柄那一圈）和**轴心十字**。
        ///
        /// 原生 `DecoTransformGizmoHolder.LateUpdate` 里：
        ///
        ///     if (!ADOBase.isEditingLevel) return;
        ///     ...
        ///     UpdateGizmosVisibility();
        ///
        /// 而 `UpdateGizmosVisibility` 在「选中了单个 `AddDecoration` / `AddParticle`」
        /// 时把每个 handle 的 `SetActive(true)`（`Assembly-CSharp.decompiled.cs:35886`）。
        ///
        /// 轴心十字同理：`decPivot.UpdatePivotCrossImage(enable)` 在单选时
        /// `gizmoTransform.gameObject.SetActive(true)`（`:154981`）。
        ///
        /// 工作台自己的装饰物列表和画面拾取都会走原生 `SelectDecoration`
        /// （`EditorDecorationList.cs:1375`、`EditorSceneInteraction.cs:866`），
        /// 而那条路会调这两个显示方法 —— 所以选中一件装饰物之后，预览画面上
        /// 就多了一圈手柄和一个十字。
        ///
        /// **不压 `selectionBordersObject`。** 那是用户能看到的「我选中了什么」
        /// 反馈，压掉反而看不见自己在改哪一件。它由 `ClearDecorationBorders`
        /// 在关工作台/取消选中时清。
        /// </summary>
        private static void SuppressDecorationGizmos()
        {
            CacheDecorationGizmoRoots();

            if (decorationGizmoRoot != null && decorationGizmoRoot.activeSelf)
            {
                decorationGizmoWasActive = true;
                decorationGizmoRoot.SetActive(false);
            }
            if (decorationPivotRoot != null && decorationPivotRoot.activeSelf)
            {
                decorationPivotWasActive = true;
                decorationPivotRoot.SetActive(false);
            }
        }

        /// <summary>
        /// 从 `scnEditor` 上把两个 require 的根对象取出来缓存。
        ///
        /// 用反射而不是直接读字段：这两个字段是 public，但类型
        /// （`DecoTransformGizmoHolder` / `DecorationPivot`）都在游戏程序集里，
        /// 引用它们要写死类型名 —— 一个游戏小更新改了名字就编不过。
        /// 反射 `GetValue` 拿 `MonoBehaviour` 再取 `.gameObject` 就够了。
        /// </summary>
        private static void CacheDecorationGizmoRoots()
        {
            if (!gizmoCacheDirty && decorationGizmoCacheDone)
            {
                return;
            }
            gizmoCacheDirty = false;
            decorationGizmoCacheDone = true;

            decorationGizmoRoot = ReadComponentGameObject(decorationGizmoFieldName);
            decorationPivotRoot = ReadComponentGameObject(decorationPivotFieldName);
        }

        private const string decorationGizmoFieldName = "decTransformGizmo";
        private const string decorationPivotFieldName = "decPivot";

        private static FieldInfo decorationGizmoField;
        private static FieldInfo decorationPivotField;

        /// <summary>
        /// 读 `scnEditor` 上某个公开字段，取它对应的 `GameObject`。
        /// 字段不存在返回 null（游戏版本变了也不该让预览炸）。
        /// </summary>
        private static GameObject ReadComponentGameObject(string fieldName)
        {
            scnEditor editor = scnEditor.instance;
            if (editor == null)
            {
                return null;
            }

            try
            {
                FieldInfo field;
                if (fieldName == decorationGizmoFieldName)
                {
                    if (decorationGizmoField == null)
                    {
                        decorationGizmoField = typeof(scnEditor).GetField(
                            fieldName, BindingFlags.Instance | BindingFlags.Public);
                    }
                    field = decorationGizmoField;
                }
                else
                {
                    if (decorationPivotField == null)
                    {
                        decorationPivotField = typeof(scnEditor).GetField(
                            fieldName, BindingFlags.Instance | BindingFlags.Public);
                    }
                    field = decorationPivotField;
                }

                if (field == null)
                {
                    return null;
                }

                object value = field.GetValue(editor);
                Component component = value as Component;
                return component == null ? null : component.gameObject;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 关工作台时把两个手柄交回给原生。
        ///
        /// **只还「我们压下去的那个」。** 无脑 `SetActive(true)` 是错的 ——
        /// 原版的显隐是条件式的（`UpdateGizmosVisibility` 只在单选时点亮），
        /// 无脑点亮会在没有选中时也亮一圈手柄。
        ///
        /// 但也不能不管：根对象停着的时候，它的 `LateUpdate` 根本不跑，
        /// 原生再也不会重算 —— 手柄会永久卡在灭的状态，作者就再也看不见
        /// 缩放手柄了。所以开着的那个要还成开着，让原生下一帧按自己的条件
        /// 重新算一遍。
        /// </summary>
        private static void ReleaseDecorationGizmos()
        {
            if (decorationGizmoRoot != null && decorationGizmoWasActive
                && !decorationGizmoRoot.activeSelf)
            {
                decorationGizmoRoot.SetActive(true);
            }
            if (decorationPivotRoot != null && decorationPivotWasActive
                && !decorationPivotRoot.activeSelf)
            {
                decorationPivotRoot.SetActive(true);
            }

            decorationGizmoWasActive = false;
            decorationPivotWasActive = false;
            decorationGizmoRoot = null;
            decorationPivotRoot = null;
            decorationGizmoCacheDone = false;
            gizmoCacheDirty = true;
        }
    }
}
