using FluentAssertions;
using MES.Contracts.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ProductionService.Application.Services;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Interfaces;
using ProductionService.Domain.Services;
using Xunit;

namespace ProductionService.Tests.R21;

/// <summary>R21 (phía phát) — ProductionService phát cảnh báo dừng máy, OEE dưới mục tiêu, tín hiệu AI.</summary>
public class R21AlertPublishingTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Station = Guid.NewGuid(), Shift = Guid.NewGuid();

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset At = Now;
        public override DateTimeOffset GetUtcNow() => At;
    }

    private sealed class Publisher : IAlertPublisher
    {
        public readonly List<object> Messages = new();
        public Task PublishAsync<T>(T message, CancellationToken ct = default) where T : class
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class Settings : IOeeSettingsProvider
    {
        public EffectiveOeeSettings Value = new(Station, 0.85m, 120, 15, 20, 24, false, null, null);
        public Task<EffectiveOeeSettings> GetEffectiveAsync(Guid? stationId, CancellationToken ct = default) => Task.FromResult(Value);
    }

    private static (AlertService Svc, Publisher Pub, Clock Clock, List<EquipmentStateEvent> Events, List<OeeResult> Results, Settings Settings) Create()
    {
        var events = new List<EquipmentStateEvent>();
        var results = new List<OeeResult>();
        var master = new Mock<IOeeMasterDirectory>();
        master.Setup(m => m.GetStationsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[]
        {
            new StationInfo(Station, "CNC-01", "CNC 01", null, EquipmentLevel.WorkCenter, true),
            new StationInfo(Guid.NewGuid(), "M9", "Không theo dõi", null, EquipmentLevel.WorkCenter, false)
        });
        var repo = new Mock<IEquipmentStateRepository>();
        repo.Setup(r => r.GetOpenAsync(It.IsAny<IReadOnlyCollection<Guid>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => events.Where(e => e.IsOpen).ToList());
        repo.Setup(r => r.QueryAsync(It.IsAny<Guid?>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), null, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => events.Where(e => e.LossReasonId == SystemLossReasons.Unassigned).ToList());
        var oee = new Mock<IOeeResultRepository>();
        oee.Setup(o => o.QueryAsync(It.IsAny<IReadOnlyCollection<Guid>?>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => results);

        var publisher = new Publisher();
        var clock = new Clock();
        var settings = new Settings();
        var svc = new AlertService(master.Object, repo.Object, oee.Object, settings, publisher, new AlertDedup(), clock, NullLogger<AlertService>.Instance);
        return (svc, publisher, clock, events, results, settings);
    }

    [Fact]
    public async Task LongDowntime_PublishedOnce_PerOpenEvent()
    {
        var (svc, pub, clock, events, _, _) = Create();
        events.Add(new EquipmentStateEvent { Id = Guid.NewGuid(), StationId = Station, State = EquipmentState.Down, StartedAtUtc = Now.AddMinutes(-20) });

        (await svc.ScanAsync()).Should().Be(1);
        var alert = pub.Messages.OfType<DowntimeAlertEvent>().Single();
        (alert.Kind, alert.StationCode, alert.DurationMin).Should().Be(("Long", "CNC-01", 20));

        clock.At = Now.AddMinutes(5);
        (await svc.ScanAsync()).Should().Be(0, "chặn phát trùng trong 30 phút");
        clock.At = Now.AddMinutes(31);
        (await svc.ScanAsync()).Should().Be(1);
    }

    [Fact]
    public async Task ShortDowntime_NotPublished()
    {
        var (svc, pub, _, events, _, _) = Create();
        events.Add(new EquipmentStateEvent { Id = Guid.NewGuid(), StationId = Station, State = EquipmentState.Down, StartedAtUtc = Now.AddMinutes(-5) });
        (await svc.ScanAsync()).Should().Be(0);
        pub.Messages.Should().BeEmpty();
    }

    [Fact]
    public async Task UnassignedReason_OverThreshold_IsPublished()
    {
        var (svc, pub, _, events, _, _) = Create();
        events.Add(new EquipmentStateEvent
        {
            Id = Guid.NewGuid(), StationId = Station, State = EquipmentState.Down, StartedAtUtc = Now.AddMinutes(-60),
            EndedAtUtc = Now.AddMinutes(-25), LossReasonId = SystemLossReasons.Unassigned
        });

        (await svc.ScanAsync()).Should().Be(1);
        pub.Messages.OfType<DowntimeAlertEvent>().Single().Kind.Should().Be("UnassignedReason");
    }

    [Fact]
    public async Task OeeBelowTarget_PublishedOnlyForFinishedShiftUnderTarget()
    {
        var (svc, pub, _, _, results, _) = Create();
        results.Add(Result(0.62m, Now.AddHours(-2)));          // ca đã kết thúc, dưới mục tiêu
        results.Add(Result(0.91m, Now.AddHours(-3), "B"));     // trên mục tiêu
        results.Add(Result(0.40m, Now.AddHours(2), "C"));      // ca chưa kết thúc

        (await svc.ScanAsync()).Should().Be(1);
        var alert = pub.Messages.OfType<OeeBelowTargetEvent>().Single();
        (alert.Oee, alert.Target, alert.ShiftCode).Should().Be((0.62m, 0.85m, "A"));
    }

    [Fact]
    public async Task NoTargetConfigured_SkipsOeeAlert()
    {
        var (svc, pub, _, _, results, settings) = Create();
        settings.Value = settings.Value with { OeeTarget = null };
        results.Add(Result(0.1m, Now.AddHours(-1)));
        (await svc.ScanAsync()).Should().Be(0);
        pub.Messages.Should().BeEmpty();
    }

    private static OeeResult Result(decimal oee, DateTimeOffset periodEnd, string shiftCode = "A") => new()
    {
        StationId = Station,
        ShiftConfigId = Shift,
        ShiftCode = shiftCode,
        ShiftDate = new DateOnly(2026, 10, 5),
        PeriodStartUtc = periodEnd.AddHours(-8),
        PeriodEndUtc = periodEnd,
        Oee = oee
    };

    [Fact]
    public async Task AiSignal_Received_PublishesNotificationEvent()
    {
        var repo = new Mock<IAiSignalRepository>();
        repo.Setup(r => r.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync((AiSignal?)null);
        var publisher = new Publisher();
        var svc = new AiSignalService(repo.Object, Mock.Of<IMaintenanceOrderClient>(), publisher, new Clock());

        var explanation = new string('x', 400);
        await svc.ReceiveAsync(new AiSignalRequest(Guid.NewGuid(), "ANOMALY", Station, "station", Station.ToString("D"), "CNC-01", Now,
            Now.AddHours(-2), Now, explanation, null, 0.66m, null, null, null));

        var evt = publisher.Messages.OfType<AiSignalReceivedEvent>().Single();
        (evt.DetectorCode, evt.StationId, evt.Confidence).Should().Be(("ANOMALY", Station, 0.66m));
        evt.ExplanationShort.Should().HaveLength(300, "cắt còn 300 ký tự");
    }
}
