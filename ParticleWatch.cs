namespace ADOFAIEditorStudio
{
    /// <summary>
    /// 拖动播放头期间的状态标记，只给装饰物域用。
    ///
    /// **类名保留 `ParticleWatch` 是历史原因。** 它原来还负责
    /// 「拖动开始时拍快照、拖动中把快照里在播的粒子重新 Play()」，
    /// 2026-11-22 整块删掉了 —— 那是个比 `ParticlePreviewDomain` 的
    /// 确定性重启逻辑更早的补丁，留着等于**同一个播放状态有两个写入方**：
    ///
    ///   · 域按谱面时间决定谁该播（Start 事件、visible、autoPlay 全在那边）；
    ///   · 快照按「拖动开始那一刻谁在播」决定，跟当前播放头时间无关。
    ///
    /// 两者打架的实测症状：第一次播放正常，拖回去再播，2833 格才该出现的
    /// `sed_starlgtwavf` 在 2731 格就亮了。探针 `[粒子出现]` 里能直接看到
    /// `playing=True` 而 `mode=-`（域没点过任何 Start 动作），说明是快照
    /// 路径点的火；域随后把它停掉、闩位 `ParticlesStoppedForNoAction`
    /// 却是 true，于是不再停 —— 发射器在事件之前一直续着。
    ///
    /// 现在粒子播放状态**只有 `ParticlePreviewDomain` 一个写入方**，
    /// 这个类只剩下这个标记：拖动时让装饰物域别写粒子装饰物的位置。
    /// </summary>
    internal static class ParticleWatch
    {
        /// <summary>
        /// 时间轴正在拖播放头（或滚轮扫时间）。
        ///
        /// 粒子装饰物在这个标记为真的时候别写位置（见
        /// `DecorationCorePreviewDomain` 里的 `holdParticle`）。
        /// 拖动结束后会照常补写一次，位置不会丢。
        /// </summary>
        internal static bool ScrubbingActive;
    }
}
