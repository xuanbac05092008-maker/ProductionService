using FluentAssertions;
using ProductionService.Domain.Entities;
using Xunit;

namespace ProductionService.Tests;

public class ProductionOrderTests
{
    [Theory]
    [InlineData(ProductionOrderStatus.Planned, ProductionOrderStatus.Released, true)]
    [InlineData(ProductionOrderStatus.Released, ProductionOrderStatus.Dispatched, true)]
    [InlineData(ProductionOrderStatus.Dispatched, ProductionOrderStatus.InProgress, true)]
    [InlineData(ProductionOrderStatus.InProgress, ProductionOrderStatus.Completed, true)]
    [InlineData(ProductionOrderStatus.Completed, ProductionOrderStatus.Closed, true)]
    [InlineData(ProductionOrderStatus.Planned, ProductionOrderStatus.Completed, false)]
    [InlineData(ProductionOrderStatus.Completed, ProductionOrderStatus.Planned, false)]
    [InlineData(ProductionOrderStatus.Closed, ProductionOrderStatus.Released, false)]
    [InlineData(ProductionOrderStatus.Cancelled, ProductionOrderStatus.Released, false)]
    public void CanTransitionTo_Should_Enforce_Lifecycle(ProductionOrderStatus from, ProductionOrderStatus to, bool expected)
    {
        var order = new ProductionOrder { Status = from };
        order.CanTransitionTo(to).Should().Be(expected);
    }

    [Theory]
    [InlineData(ProductionOrderStatus.Planned)]
    [InlineData(ProductionOrderStatus.Released)]
    [InlineData(ProductionOrderStatus.Dispatched)]
    public void Cancellable_States_Should_Allow_Cancel(ProductionOrderStatus from)
    {
        var order = new ProductionOrder { Status = from };
        order.CanTransitionTo(ProductionOrderStatus.Cancelled).Should().BeTrue();
    }
}
