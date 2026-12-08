namespace KycDemo.Signup;

// Live counters for the dashboard (shared by the whole app)
public static class Stats
{
    public static int Queued;      // waiting in RabbitMQ
    public static int Processing;  // currently "at the provider"
    public static int Completed;   // finished

    public static void Reset() => Queued = Processing = Completed = 0;
}