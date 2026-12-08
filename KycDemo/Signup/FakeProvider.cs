namespace KycDemo.Signup;

// Pretends to be the slow third-party verification provider
public static class FakeProvider
{
    // OFF: the thread is stuck doing nothing until the provider answers
    public static void VerifyBlocking(int delaySeconds) =>
        Thread.Sleep(TimeSpan.FromSeconds(delaySeconds));

    // ON: waits without holding a thread
    public static Task VerifyAsync(int delaySeconds) =>
        Task.Delay(TimeSpan.FromSeconds(delaySeconds));
}