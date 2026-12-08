# KycDemo

A demo of handling a **slow third-party API at high volume** without making clients wait.

The scenario: about **10,000 requests per minute** against a provider that takes about **60 seconds** to answer. Instead of holding an HTTP request open for each call, the API saves the request, puts it on a queue, and answers within **3 seconds**. A background worker makes the slow call, and the result comes back through a second queue.

Built with **ASP.NET Core (.NET 10)**, **Blazor**, **RabbitMQ**, **SQL Server** (EF Core) and **SignalR**. A fake provider stands in for the real third party, with a configurable delay.

## How it works

```
Client ──POST──► API ──► SQL Server (operation: Pending → Sent)
                  │
                  └──► RabbitMQ "signups" ──► Worker ──► Fake provider (slow)
                                                │
API ◄── Reply consumer ◄── RabbitMQ "signup-replies" ◄──┘
  │         │
  │         └── saves Completed in SQL, pushes the result over SignalR
  │
  └── waits up to 3 s:  reply in time → 200 + result
                        no reply      → 202 + operationId (client polls or listens on SignalR)
```

1. The client sends `POST /api/signup` with an `Idempotency-Key` header.
2. The API saves an operation in SQL Server. A repeated key returns the existing operation instead of creating a new one.
3. The request goes on the `signups` queue with a `CorrelationId` (the operation ID) and a `ReplyTo` (the reply queue).
4. The worker takes it, calls the provider, and publishes the result to `signup-replies`.
5. The reply consumer saves the result, wakes the HTTP request if it is still inside its 3-second wait, and pushes the result over SignalR.
6. After a 202, the client gets the result by polling `GET /api/signup/{id}` or through a SignalR push.

Operation statuses: `Pending → Sent → Processing → Completed` (or `Failed`).

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download) and Visual Studio 2022 (or later)
- SQL Server (local), e.g. with SQL Server Management Studio
- A RabbitMQ server: a hosted one such as CloudAMQP, or a local one in Docker:

  ```
  docker run -d --name rabbitmq -p 5672:5672 -p 15672:15672 rabbitmq:3-management
  ```

  The management page is then at http://localhost:15672 (user `guest`, password `guest`).

## Setup

### 1. RabbitMQ address (user secrets)

The RabbitMQ address contains a password, so it is kept out of the code. In Visual Studio, right-click the **KycDemo** project → **Manage User Secrets**, and add:

```json
{
  "RabbitMq": {
    "Uri": "amqps://USER:PASSWORD@HOST/VHOST"
  }
}
```

For a local Docker RabbitMQ, use `amqp://guest:guest@localhost:5672/`.

### 2. SQL Server connection

`KycDemo/appsettings.Development.json` holds the connection string. The default uses Windows Authentication on `localhost`:

```json
"ConnectionStrings": {
  "KycDb": "Server=localhost;Database=KycDemo;Trusted_Connection=True;TrustServerCertificate=True"
}
```

Change `Server=` if your SQL Server has a different name.

### 3. Create the database

In Visual Studio: **Tools → NuGet Package Manager → Package Manager Console**, set **Default project** to **KycDemo**, then run:

```
Update-Database
```

This creates the `KycDemo` database and the `Operations` table.

### 4. Run

Set **KycDemo** as the startup project and run it (F5). The app starts at http://localhost:5015.

## Pages and endpoints

| Address | What it is |
|---|---|
| `/signup` | A customer form: submits one request and shows the result (200 directly, or 202 then polling) |
| `/loadtest` | Sends many requests per minute and shows live counters, run history and every request's status |
| `POST /api/signup?name=...` | Starts a request. Optional: `delay` (provider seconds, default 60), `useQueue` (default `true`), header `Idempotency-Key` |
| `GET /api/signup/{id}` | The current status and result of one operation |
| `/hubs/signup` | SignalR hub: call `Watch(operationId)`, then receive `Completed(operationId, result)` |

## The load test

On `/loadtest`:

- **Message broker solution ON / OFF**: OFF runs the provider call inside the HTTP request (blocking a thread), to show the problem. ON uses the queue.
- **Get results by SignalR**: compares SignalR pushes with polling every 5 seconds.
- **Provider delay** and **Signups per minute**: the load to simulate.

Useful runs:

| Run | What it shows |
|---|---|
| OFF, 60 s delay, 1000 per minute | Threads run out, response times climb, requests fail |
| ON, 60 s delay, 1000 per minute | Every request is answered with 202 in about 3 s; the server stays healthy |
| ON, 20 s delay, 50 per minute, polling then SignalR | SignalR needs far fewer status checks and delivers results sooner |

## Configuration

| Setting | Where | Default |
|---|---|---|
| Worker concurrency (provider calls at once) | `MaxConcurrent` in `Signup/SignupWorker.cs` | 100 |
| Wait before answering 202 | `DemoEndpoints.cs` (`WaitAsync`) | 3 s |
| Polling interval / client timeout | `LoadTest.razor`, `Signup.razor` | 5 s / 5 min |

With a 60-second provider, completions per minute ≈ `MaxConcurrent`. To keep up with 1,000 requests per minute, raise it to about 1,000.

## Project structure

```
KycDemo/                        Server project (API, background services, server-side pages)
  Program.cs                    Service registration and startup
  DemoEndpoints.cs              POST /api/signup and GET /api/signup/{id}
  Signup/
    OperationStore.cs           Reads and writes operations in SQL Server
    KycDbContext.cs             EF Core model for the Operations table
    SignupQueue.cs              RabbitMQ connection and publishing
    SignupWorker.cs             Takes requests from the queue, calls the provider, sends replies
    ReplyConsumer.cs            Takes replies, saves results, wakes waiting requests, pushes over SignalR
    ReplyWaiter.cs              Lets an HTTP request wait up to 3 s for its reply
    SignupHub.cs                SignalR hub
    FakeProvider.cs             The simulated slow third party
    Stats.cs                    Counters for the dashboard
  Components/
    Pages/LoadTest.razor        The load test page
    Dashboard/                  Dashboard components (counters, run history, requests table)
  Migrations/                   EF Core migrations
KycDemo.Client/                 Browser (WebAssembly) project
  Pages/Signup.razor            The customer signup page
```

## Known limitations

This is a demo, not production code:

- Runs as a single node; the worker runs inside the API app.
- No retries or dead-letter queue for provider errors.
- No reconciliation job for replies that never arrive; such operations stay in `Sent` or `Processing`.
- If RabbitMQ is down, the request fails with 500 (production would use the outbox pattern).
- SignalR has no backplane, so it only works with one server.
