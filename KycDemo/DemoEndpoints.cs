using KycDemo.Signup;
using Microsoft.AspNetCore.Mvc;

public static class DemoEndpoints
{
    public static void MapDemoEndpoints(this WebApplication app)
    {
        app.MapPost("/api/signup", async (
            string name,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, // sent by the client, same value on retries
            SignupQueue queue,
            OperationStore operations,
            ReplyWaiter replies,
            bool useQueue = true, // defaults, so the Signup page works without sending them
            int delay = 60) =>
        {
            if (!useQueue)
            {
                // OFF: this thread is blocked; the customer waits the whole time
                Interlocked.Increment(ref Stats.Processing);
                FakeProvider.VerifyBlocking(delay);
                Interlocked.Decrement(ref Stats.Processing);
                Interlocked.Increment(ref Stats.Completed);
                return Results.Ok($"{name} verified");
            }

            // No key sent (e.g. the load test)? Make one, so every call still gets an operation.
            idempotencyKey ??= Guid.NewGuid().ToString();

            // 1. New request or a retry? (INSERT, or find the existing row by its key)
            var (operationId, isNew) = await operations.StartAsync(idempotencyKey, name);

            if (!isNew)
            {
                // Retry: never queue twice. Return the saved result if we already have it.
                var existing = await operations.GetAsync(operationId);
                return existing?.Status == "Completed"
                    ? Results.Ok(new { operationId, status = "Completed", result = existing.Result })
                    : Results.Accepted($"/api/signup/{operationId}", new { operationId, status = "Processing" });
            }

            // 2. Start listening for the reply BEFORE sending, so we can't miss a fast one
            var reply = replies.Register(operationId);

            // 3. Mark Sent and put it in the queue
            await operations.SetStatusAsync(operationId, "Sent");
            Interlocked.Increment(ref Stats.Queued);
            try
            {
                await queue.PublishAsync(new SignupMessage(operationId, name, delay));
            }
            catch
            {
                replies.Cancel(operationId);
                await operations.SetStatusAsync(operationId, "Failed", "Could not queue the request");
                throw;
            }

            // 4. Wait up to 3 seconds for the answer
            try
            {
                var result = await reply.WaitAsync(TimeSpan.FromSeconds(3));
                await operations.SetHttpCodeAsync(operationId, 200);
                return Results.Ok(new { operationId, status = "Completed", result }); // fast: 200
            }
            catch (TimeoutException)
            {
                // Slow: stop waiting and answer 202. The ReplyConsumer will still save the result later.
                replies.Cancel(operationId);
                await operations.SetHttpCodeAsync(operationId, 202);
                return Results.Accepted($"/api/signup/{operationId}", new { operationId, status = "Processing" });
            }
        });

        // Check on one operation later (polling, or a backup check when using SignalR)
        app.MapGet("/api/signup/{id:guid}", async (Guid id, OperationStore operations) =>
            await operations.GetAsync(id) is { } op ? Results.Ok(op) : Results.NotFound());
    }
}