namespace Trellis.Messaging.AzureServiceBus.Tests;

using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Trellis.Mediator;

public class AzureServiceBusRegistrationTests
{
    private static readonly IntegrationEventNameMap Map = new(
    [
        new KeyValuePair<string, Type>(OrderPlaced.WireName, typeof(OrderPlaced)),
    ]);

    [Fact]
    public async Task AddPublisher_ReplacesUnkeyedPublisherAndPreservesKeyedPublisher()
    {
        var services = new ServiceCollection();
        var auditPublisher = new NoOpPublisher();
        services.AddSingleton<IIntegrationEventPublisher, NoOpPublisher>();
        services.AddKeyedSingleton<IIntegrationEventPublisher>("audit", auditPublisher);
        services.AddSingleton(_ => new ServiceBusClient(OfflineConnectionString));
        services.AddLogging();

        services.AddAzureServiceBusIntegrationEventPublisher(Map);

        await using var provider = services.BuildServiceProvider();
        provider.GetServices<IIntegrationEventPublisher>().Should().ContainSingle()
            .Which.Should().BeOfType<ServiceBusIntegrationEventPublisher>();
        provider.GetKeyedService<IIntegrationEventPublisher>("audit").Should().BeSameAs(auditPublisher);
    }

    [Fact]
    public void AddPublisher_IsOrderIndependentWithRespectToAnExistingPublisher()
    {
        var services = new ServiceCollection();
        services.AddAzureServiceBusIntegrationEventPublisher(Map);
        services.AddSingleton<IIntegrationEventPublisher, NoOpPublisher>();
        services.AddAzureServiceBusIntegrationEventPublisher(Map);

        services.Where(d => d.ServiceType == typeof(IIntegrationEventPublisher)).Should().ContainSingle();
        Resolve<IIntegrationEventPublisher>(services).Should().BeOfType<ServiceBusIntegrationEventPublisher>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartAsync_PublisherRegisteredAfterLocalInboxDelivery_RejectsConflict(bool replacePublisher)
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScoped<IInboxDispatcher, NoOpInbox>();
        builder.Services.AddLocalInboxDelivery();
        if (replacePublisher)
        {
            builder.Services.AddSingleton(_ => new ServiceBusClient(OfflineConnectionString));
            builder.Services.AddAzureServiceBusIntegrationEventPublisher(Map);
        }
        else
        {
            builder.Services.AddSingleton<IIntegrationEventPublisher, NoOpPublisher>();
        }

        using var host = builder.Build();
        var start = () => host.StartAsync(ct);

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Local inbox delivery*only*publisher*");
    }

    [Fact]
    public async Task StartAsync_ConflictingPublisherFactoryThrows_ReportsConfigurationConflictWithoutBuildingIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScoped<IInboxDispatcher, NoOpInbox>();
        builder.Services.AddLocalInboxDelivery();
        builder.Services.AddSingleton<IIntegrationEventPublisher>(
            _ => throw new InvalidOperationException("Broker connection is not configured."));

        using var host = builder.Build();
        var start = () => host.StartAsync(ct);

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Local inbox delivery*only*publisher*");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartAsync_LocalInboxWithoutUnkeyedDispatcher_RejectsConfiguration(bool keyedOnly)
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddLocalInboxDelivery();
        if (keyedOnly)
            builder.Services.AddKeyedScoped<IInboxDispatcher, NoOpInbox>("other");

        using var host = builder.Build();
        var start = () => host.StartAsync(ct);

        await start.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*requires an unkeyed IInboxDispatcher*");
    }

    [Fact]
    public async Task StartAsync_LocalInboxWithKeyedPublisher_AllowsStartup()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScoped<IInboxDispatcher, NoOpInbox>();
        builder.Services.AddLocalInboxDelivery();
        builder.Services.AddKeyedSingleton<IIntegrationEventPublisher, NoOpPublisher>("other");

        using var host = builder.Build();
        await host.StartAsync(ct);
        await host.StopAsync(ct);
    }

    [Fact]
    public async Task StartAsync_LocalInboxDispatcherNeedsHostedInitialization_AllowsStartup()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = Host.CreateApplicationBuilder();
        var initializer = new InboxInitializer();
        builder.Services.AddHostedService(_ => initializer);
        builder.Services.AddScoped<IInboxDispatcher>(_ => initializer.Started
            ? new NoOpInbox()
            : throw new InvalidOperationException("The inbox is not initialized."));
        builder.Services.AddLocalInboxDelivery();

        using var host = builder.Build();
        await host.StartAsync(ct);
        await using var scope = host.Services.CreateAsyncScope();
        var publisher = scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>();
        await publisher.PublishAsync(
            new OutboundIntegrationMessage(Guid.CreateVersion7(), new OrderPlaced("ORD-1", DateTimeOffset.UnixEpoch)), ct);
        await host.StopAsync(ct);
    }

    [Fact]
    public void AddConsumer_RegistersTheHostedService()
    {
        var services = new ServiceCollection();

        services.AddAzureServiceBusIntegrationEventConsumer(
            Map, o => o.Subscribe(OrderPlaced.WireName, "billing"));

        WithInfrastructure(services).BuildServiceProvider().GetServices<IHostedService>()
            .Should().ContainSingle(s => s is ServiceBusInboxConsumer);
    }

    [Fact]
    public void AddConsumer_CalledTwice_RunsOneConsumerCarryingBothCallersSubscriptions()
    {
        var services = new ServiceCollection();

        services.AddAzureServiceBusIntegrationEventConsumer(Map, static o => o.Subscribe("topic-a", "s"));
        services.AddAzureServiceBusIntegrationEventConsumer(Map, static o => o.Subscribe("topic-b", "s"));

        var provider = WithInfrastructure(services).BuildServiceProvider();

        // Two hosted services would each open a receiver on every configured subscription, doubling delivery.
        provider.GetServices<IHostedService>().Should().ContainSingle(s => s is ServiceBusInboxConsumer);
        provider.GetRequiredService<IOptions<AzureServiceBusConsumerOptions>>().Value.Subscriptions
            .Select(s => s.TopicName).Should().BeEquivalentTo(["topic-a", "topic-b"]);
    }

    [Fact]
    public void AddConsumer_WithoutSubscriptions_ThrowsAtRegistration()
    {
        var services = new ServiceCollection();

        var act = () => services.AddAzureServiceBusIntegrationEventConsumer(Map, static _ => { });

        act.Should().Throw<InvalidOperationException>().WithMessage("*no subscriptions*");
    }

    [Fact]
    public void AddConsumer_WithDuplicateSubscription_ThrowsAtRegistration()
    {
        var services = new ServiceCollection();

        var act = () => services.AddAzureServiceBusIntegrationEventConsumer(
            Map, static o => o.Subscribe("t", "s").Subscribe("t", "s"));

        act.Should().Throw<InvalidOperationException>().WithMessage("*more than once*");
    }

    [Fact]
    public void AddConsumer_WithZeroConcurrency_ThrowsAtRegistration()
    {
        var services = new ServiceCollection();

        var act = () => services.AddAzureServiceBusIntegrationEventConsumer(
            Map, static o => o.Subscribe("t", "s").MaxConcurrentCalls = 0);

        act.Should().Throw<InvalidOperationException>().WithMessage("*MaxConcurrentCalls*");
    }

    [Fact]
    public void AddConsumer_WithNegativePrefetch_ThrowsAtRegistration()
    {
        var services = new ServiceCollection();

        var act = () => services.AddAzureServiceBusIntegrationEventConsumer(
            Map, static o => o.Subscribe("t", "s").PrefetchCount = -1);

        act.Should().Throw<InvalidOperationException>().WithMessage("*PrefetchCount*");
    }

    [Fact]
    public void Subscription_WithBlankNames_Throws()
    {
        var blankTopic = () => new ServiceBusSubscription(" ", "s");
        var blankSubscription = () => new ServiceBusSubscription("t", " ");

        blankTopic.Should().Throw<ArgumentException>();
        blankSubscription.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task Publisher_WithAnUnmappedEventType_ThrowsRatherThanPublishingAnUnidentifiableMessage()
    {
        var publisher = new ServiceBusIntegrationEventPublisher(
            new ServiceBusClient("Endpoint=sb://localhost;SharedAccessKeyName=k;SharedAccessKey=v;UseDevelopmentEmulator=true;"),
            IntegrationEventNameMap.Empty,
            Microsoft.Extensions.Options.Options.Create(new AzureServiceBusPublisherOptions()),
            NullLogger<ServiceBusIntegrationEventPublisher>.Instance);

        var act = async () => await publisher.PublishAsync(
            new OutboundIntegrationMessage(Guid.CreateVersion7(), new OrderPlaced("ORD-1", DateTimeOffset.UnixEpoch)),
            CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*IntegrationEventName*");
    }

    [Fact]
    public void AddConsumer_CalledTwiceWithTheSameSubscription_ThrowsRatherThanRunningTwoCompetingProcessors()
    {
        var services = new ServiceCollection();
        services.AddAzureServiceBusIntegrationEventConsumer(Map, static o => o.Subscribe("topic-a", "s"));

        // Each call validates its own configuration and passes; only the accumulated instance is wrong.
        var act = () => services.AddAzureServiceBusIntegrationEventConsumer(
            Map, static o => o.Subscribe("topic-a", "s"));

        act.Should().Throw<InvalidOperationException>().WithMessage("*more than once*");
    }

    [Fact]
    public void PublisherOptions_RejectNullRatherThanFailingWithANullReferenceOnTheFirstPublish()
    {
        var options = new AzureServiceBusPublisherOptions();

        var nullResolver = () => options.TopicNameResolver = null!;
        var nullJson = () => options.JsonSerializerOptions = null!;

        nullResolver.Should().Throw<ArgumentNullException>();
        nullJson.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void ConsumerOptions_RejectNullJsonSerializerOptions()
    {
        var options = new AzureServiceBusConsumerOptions();

        var act = () => options.JsonSerializerOptions = null!;

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void PublisherOptions_DefaultToTopicPerContract()
    {
        var options = new AzureServiceBusPublisherOptions();

        // The documented default layout: each contract owns a topic named after its wire name.
        options.TopicNameResolver(OrderPlaced.WireName).Should().Be(OrderPlaced.WireName);
        options.MessageSource.Should().BeNull();
    }

    [Fact]
    public void Consumer_RejectsDuplicateSubscriptionsReachingItByAnyRoute()
    {
        // Subscriptions is a mutable list, so Subscribe's guard is not the only way in. The consumer
        // validates what it was actually handed, because it is the thing that starts a processor per entry.
        var options = new AzureServiceBusConsumerOptions();
        options.Subscriptions.Add(new ServiceBusSubscription("orders", "billing"));
        options.Subscriptions.Add(new ServiceBusSubscription("orders", "billing"));

        var act = () => new ServiceBusInboxConsumer(
            new ServiceBusClient(OfflineConnectionString),
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            Map,
            Microsoft.Extensions.Options.Options.Create(options),
            NullLogger<ServiceBusInboxConsumer>.Instance);

        act.Should().Throw<InvalidOperationException>().WithMessage("*more than once*");
    }

    private sealed class NoOpPublisher : IIntegrationEventPublisher
    {
        public ValueTask PublishAsync(OutboundIntegrationMessage message, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }

    private const string OfflineConnectionString =
        "Endpoint=sb://localhost;SharedAccessKeyName=k;SharedAccessKey=v;UseDevelopmentEmulator=true;";

    private sealed class InboxInitializer : IHostedService
    {
        public bool Started { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Started = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NoOpInbox : IInboxDispatcher
    {
        public Task<InboxDispatchOutcome> DispatchAsync(IntegrationEnvelope envelope, CancellationToken cancellationToken) =>
            Task.FromResult(InboxDispatchOutcome.Processed);
    }

    private static IServiceCollection WithInfrastructure(IServiceCollection services)
    {
        services.AddSingleton(new ServiceBusClient(OfflineConnectionString));
        services.AddLogging();
        return services;
    }

    private static T Resolve<T>(IServiceCollection services)
        where T : notnull =>
        WithInfrastructure(services).BuildServiceProvider().GetRequiredService<T>();

    private sealed class TopicResolverReached : Exception
    {
        public TopicResolverReached() { }

        public TopicResolverReached(string message) : base(message) { }

        public TopicResolverReached(string message, Exception innerException) : base(message, innerException) { }
    }

    [Fact]
    public async Task AddPublisher_UsesTheMapItWasGiven_EvenWhenAConsumerRegisteredADifferentOneFirst()
    {
        var services = new ServiceCollection();

        // A consumer that models no contracts at all, registered first.
        services.AddAzureServiceBusIntegrationEventConsumer(
            IntegrationEventNameMap.Empty, static o => o.Subscribe("t", "s"));

        // The publisher knows OrderPlaced. Sharing one map through the container would let the
        // consumer's empty map win and make this publisher reject an event it can name.
        services.AddAzureServiceBusIntegrationEventPublisher(
            Map, static o => o.TopicNameResolver = _ => throw new TopicResolverReached());

        var publisher = Resolve<IIntegrationEventPublisher>(services);

        var act = async () => await publisher.PublishAsync(
            new OutboundIntegrationMessage(Guid.CreateVersion7(), new OrderPlaced("ORD-1", DateTimeOffset.UnixEpoch)),
            TestContext.Current.CancellationToken);

        // Reaching the topic resolver proves the wire name resolved against the publisher's own map.
        await act.Should().ThrowAsync<TopicResolverReached>();
    }

    [Fact]
    public void Registration_DoesNotPublishTheNameMapAsASharedService()
    {
        var services = new ServiceCollection();

        services.AddAzureServiceBusIntegrationEventPublisher(Map);
        services.AddAzureServiceBusIntegrationEventConsumer(
            IntegrationEventNameMap.Empty, static o => o.Subscribe("t", "s"));

        // Each component owns the map it was registered with. A shared registration would make the
        // first caller win and silently discard the second caller's argument.
        services.Should().NotContain(d => d.ServiceType == typeof(IntegrationEventNameMap));
    }

    [Fact]
    public async Task Publisher_AfterDisposal_RefusesToPublishRatherThanCachingASenderNobodyWillClose()
    {
        var publisher = new ServiceBusIntegrationEventPublisher(
            new ServiceBusClient(OfflineConnectionString),
            Map,
            Microsoft.Extensions.Options.Options.Create(new AzureServiceBusPublisherOptions()),
            NullLogger<ServiceBusIntegrationEventPublisher>.Instance);

        await publisher.DisposeAsync();

        var act = async () => await publisher.PublishAsync(
            new OutboundIntegrationMessage(Guid.CreateVersion7(), new OrderPlaced("ORD-1", DateTimeOffset.UnixEpoch)),
            TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ObjectDisposedException>();
    }
}