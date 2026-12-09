namespace RimWorldAutoTestHarness.Runtime
{
    internal enum HarnessRunState
    {
        REQUEST_ACCEPTED,
        GAME_READY,
        DISCOVERING_CASES,
        RUNNING,
        FINALIZING,
        COMPLETE,
        BOOT_ERROR,
        RUN_ERROR
    }
}
