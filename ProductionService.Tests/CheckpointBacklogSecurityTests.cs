using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using ProductionService.Api.Controllers;
using ProductionService.Api.Security;
using Xunit;

namespace ProductionService.Tests;

public sealed class CheckpointBacklogSecurityTests
{
    [Theory]
    [InlineData(nameof(WorkOrdersController.GetAllAsync), ProductionPermissions.WorkOrdersRead)]
    [InlineData(nameof(WorkOrdersController.GetByIdAsync), ProductionPermissions.WorkOrdersRead)]
    [InlineData(nameof(WorkOrdersController.CreateAsync), ProductionPermissions.WorkOrdersManage)]
    [InlineData(nameof(WorkOrdersController.UpdateAsync), ProductionPermissions.WorkOrdersManage)]
    [InlineData(nameof(WorkOrdersController.DeleteAsync), ProductionPermissions.WorkOrdersManage)]
    [InlineData(nameof(WorkOrdersController.ReleaseAsync), ProductionPermissions.WorkOrdersManage)]
    [InlineData(nameof(WorkOrdersController.DispatchAsync), ProductionPermissions.WorkOrdersManage)]
    [InlineData(nameof(WorkOrdersController.StartAsync), ProductionPermissions.WorkOrdersManage)]
    [InlineData(nameof(WorkOrdersController.CompleteAsync), ProductionPermissions.WorkOrdersManage)]
    [InlineData(nameof(WorkOrdersController.CloseAsync), ProductionPermissions.WorkOrdersManage)]
    [InlineData(nameof(WorkOrdersController.CancelAsync), ProductionPermissions.WorkOrdersManage)]
    public void WorkOrderEndpoints_UseDomainPolicies(string methodName, string policy)
    {
        var auth = typeof(WorkOrdersController).GetMethod(methodName)!
            .GetCustomAttributes<AuthorizeAttribute>();

        auth.Should().ContainSingle(x => x.Policy == policy);
    }
}
