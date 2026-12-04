namespace TimeManagementBackend.Exceptions;

public class BreakTooShortException(int requiredMinutes, int elapsedMinutes)
    : Exception($"Minimum break is {requiredMinutes} min per day; only {elapsedMinutes} min taken today.")
{
    public int RequiredMinutes { get; } = requiredMinutes;
    public int ElapsedMinutes { get; } = elapsedMinutes;
}
