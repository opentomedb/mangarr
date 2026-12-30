namespace NzbDrone.Core.HealthCheck
{
    // A notice the user can put away for what it names now (2026-12-29); its own check remembers what that was.
    public interface IDismissableHealthCheck
    {
        void Dismiss();
    }
}
