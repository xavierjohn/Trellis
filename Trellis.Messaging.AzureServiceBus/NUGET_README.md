# Trellis.Messaging.AzureServiceBus

[![NuGet Package](https://img.shields.io/nuget/v/Trellis.Messaging.AzureServiceBus.svg)](https://www.nuget.org/packages/Trellis.Messaging.AzureServiceBus)

Azure Service Bus transport for Trellis integration events — the wire between a producer's transactional outbox and a consumer's deduplicating inbox.

## Installation

```bash
dotnet add package Trellis.Messaging.AzureServiceBus
```

## Quick Example

```csharp
services.AddAzureServiceBusIntegrationEventPublisher(
    IntegrationEventNameMap.FromAssemblies(typeof(OrderPlaced).Assembly),
    options => options.MessageSource = "orders-service");

services.AddAzureServiceBusIntegrationEventConsumer(
    IntegrationEventNameMap.FromAssemblies(typeof(OrderPlaced).Assembly),
    options => options.Subscribe("orders.order-placed.v1", "billing"));
```

Register one shared `ServiceBusClient` as a factory-created singleton
(`services.AddSingleton(_ => new ServiceBusClient(...))`) so DI owns and disposes it.
Consumers also require an `IInboxDispatcher`, normally from
`AddTrellisInbox<TContext>()`.

## Key Features

- Carries the producer's outbox row ID verbatim as the Service Bus `MessageId`, preserving inbox deduplication across redelivery.
- Carries persisted business correlation and causation plus W3C traceparent/tracestate unchanged across retries.
- Uses one topic per stable integration-event wire name by default.
- Replaces the unkeyed publisher used by the outbox relay. Keyed publishers are preserved.
- Completes processed or duplicate messages, retries handler failures, and dead-letters unusable payloads or malformed causation/source values with a reason code. Blank correlation and malformed W3C trace metadata remain processable.
- Coordinates startup and shutdown so concurrent or repeated host stops dispose each processor once while allowing in-flight handlers to settle. Caches first-caller cancellation without masking processor faults, and preserves both stop and disposal failures.

## Documentation

- [Package API reference](https://xavierjohn.github.io/Trellis/api_reference/trellis-api-messaging-azureservicebus.html)
- [Outbox guide](https://xavierjohn.github.io/Trellis/articles/integration-outbox.html)
- [Inbox guide](https://xavierjohn.github.io/Trellis/articles/integration-inbox.html)
