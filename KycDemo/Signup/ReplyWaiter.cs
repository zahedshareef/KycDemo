using System.Collections.Concurrent;

namespace KycDemo.Signup;

// Lets an HTTP request "pause" until its reply arrives (or it gives up).
// Singleton: the endpoint registers here, the ReplyConsumer completes here.
public class ReplyWaiter
{
    // operationId -> a "promise" that gets its value when the reply arrives
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<string>> _waiting = new();

    // Called by the endpoint BEFORE publishing, so even a very fast reply can't be missed
    public Task<string> Register(Guid operationId)
    {
        // RunContinuationsAsynchronously: the HTTP request resumes on its own thread,
        // not on the RabbitMQ consumer's thread
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[operationId] = tcs;
        return tcs.Task;
    }

    // Called by the ReplyConsumer: if someone is still waiting for this operation, give them the result
    public void Complete(Guid operationId, string result)
    {
        if (_waiting.TryRemove(operationId, out var tcs))
            tcs.TrySetResult(result);
    }

    // Called by the endpoint when it stops waiting (3 s passed, or publishing failed)
    public void Cancel(Guid operationId) => _waiting.TryRemove(operationId, out _);
}