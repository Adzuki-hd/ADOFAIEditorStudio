namespace ADOFAIEditorStudio.Preview
{
    internal static class FilterTriggerTiming
    {
        internal static bool Suppresses(double triggerStart, double ownStart, double frameTime)
        {
            return triggerStart <= frameTime && triggerStart > ownStart;
        }
    }
}
