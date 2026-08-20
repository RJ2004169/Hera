using Hera.Core.Metadata;
using Hera.Core.Permissions;
using Hera.Infrastructure;
using Hera.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Hera.Infrastructure.Tests;

/// <summary>
/// Covers which moves the lifecycle permits and which states lock a record. The parts that
/// touch generated tables are exercised against a real database instead; what matters here
/// is that the rules themselves are right.
/// </summary>
public class WorkflowServiceTests : IDisposable
{
    private readonly HeraDbContext _context;
    private readonly WorkflowService _workflow;
    private readonly EntityDefinition _invoice;
    private readonly EntityDefinition _contact;

    public WorkflowServiceTests()
    {
        var options = new DbContextOptionsBuilder<HeraDbContext>()
            .UseInMemoryDatabase($"workflow-{Guid.NewGuid()}")
            .Options;
        _context = new HeraDbContext(options);

        _invoice = new EntityDefinition
        {
            Id = Guid.NewGuid(), Name = "invoice", Label = "Invoice",
            TableName = "ent_invoice", IsSubmittable = true, ModuleId = Guid.NewGuid()
        };
        _contact = new EntityDefinition
        {
            Id = Guid.NewGuid(), Name = "contact", Label = "Contact",
            TableName = "ent_contact", IsSubmittable = false, ModuleId = Guid.NewGuid()
        };
        _context.EntityDefinitions.AddRange(_invoice, _contact);
        _context.SaveChanges();

        _workflow = new WorkflowService(
            _context,
            new ChildTableService(_context),
            new RecordValidator(_context));
    }

    public void Dispose() => _context.Dispose();

    private async Task SeedInvoiceWorkflow() => await _workflow.CreateDefaultWorkflowAsync(_invoice);

    [Fact]
    public async Task Default_workflow_is_draft_submitted_cancelled()
    {
        await SeedInvoiceWorkflow();

        var states = await _workflow.GetStatesAsync(_invoice.Id);

        Assert.Equal(
            new[] { "Draft", "Submitted", "Cancelled" },
            states.Select(s => s.Name));
    }

    [Fact]
    public async Task Exactly_one_state_is_initial()
    {
        await SeedInvoiceWorkflow();

        var states = await _workflow.GetStatesAsync(_invoice.Id);

        Assert.Equal("Draft", Assert.Single(states, s => s.IsInitial).Name);
    }

    [Fact]
    public async Task Only_draft_allows_editing()
    {
        await SeedInvoiceWorkflow();

        Assert.True(await _workflow.AllowsEditAsync(_invoice, "Draft"));
        Assert.False(await _workflow.AllowsEditAsync(_invoice, "Submitted"));
        Assert.False(await _workflow.AllowsEditAsync(_invoice, "Cancelled"));
    }

    [Fact]
    public async Task An_entity_without_a_workflow_is_always_editable()
    {
        // The lifecycle is opt-in; a plain entity should not inherit restrictions.
        Assert.True(await _workflow.AllowsEditAsync(_contact, null));
        Assert.True(await _workflow.AllowsEditAsync(_contact, "Submitted"));
    }

    [Fact]
    public async Task An_unrecognised_state_fails_closed()
    {
        // If the stored value and the lifecycle have diverged, refusing edits is the safer
        // of the two wrong answers.
        await SeedInvoiceWorkflow();

        Assert.False(await _workflow.AllowsEditAsync(_invoice, "Nonsense"));
    }

    [Fact]
    public async Task A_null_state_is_treated_as_the_initial_one()
    {
        // Rows written before a workflow existed have no state value.
        await SeedInvoiceWorkflow();

        Assert.True(await _workflow.AllowsEditAsync(_invoice, null));
    }

    [Fact]
    public async Task Submit_is_the_only_move_out_of_draft()
    {
        await SeedInvoiceWorkflow();

        var available = await _workflow.GetAvailableTransitionsAsync(_invoice.Id, "Draft");

        Assert.Equal("submit", Assert.Single(available).Action);
    }

    [Fact]
    public async Task Cancel_is_the_only_move_out_of_submitted()
    {
        await SeedInvoiceWorkflow();

        var available = await _workflow.GetAvailableTransitionsAsync(_invoice.Id, "Submitted");

        Assert.Equal("cancel", Assert.Single(available).Action);
    }

    [Fact]
    public async Task Amend_is_the_only_move_out_of_cancelled_and_it_creates_a_record()
    {
        await SeedInvoiceWorkflow();

        var amend = Assert.Single(
            await _workflow.GetAvailableTransitionsAsync(_invoice.Id, "Cancelled"));

        Assert.Equal("amend", amend.Action);
        Assert.True(amend.CreatesAmendment);
        // It produces a new record rather than moving this one, so it has no target state.
        Assert.Null(amend.ToStateId);
    }

    [Fact]
    public async Task Submit_and_cancel_need_different_permissions()
    {
        // Raising a document and withdrawing one are separately grantable authorities.
        await SeedInvoiceWorkflow();

        var submit = await _workflow.FindTransitionAsync(_invoice.Id, "Draft", "submit");
        var cancel = await _workflow.FindTransitionAsync(_invoice.Id, "Submitted", "cancel");
        var amend = await _workflow.FindTransitionAsync(_invoice.Id, "Cancelled", "amend");

        Assert.Equal(PermissionType.Submit, submit!.RequiredPermission);
        Assert.Equal(PermissionType.Cancel, cancel!.RequiredPermission);
        Assert.Equal(PermissionType.Amend, amend!.RequiredPermission);
    }

    [Fact]
    public async Task A_move_that_is_not_legal_from_here_is_not_found()
    {
        await SeedInvoiceWorkflow();

        Assert.Null(await _workflow.FindTransitionAsync(_invoice.Id, "Submitted", "submit"));
        Assert.Null(await _workflow.FindTransitionAsync(_invoice.Id, "Draft", "cancel"));
        Assert.Null(await _workflow.FindTransitionAsync(_invoice.Id, "Draft", "amend"));
    }

    [Fact]
    public async Task Action_lookup_ignores_case()
    {
        await SeedInvoiceWorkflow();

        Assert.NotNull(await _workflow.FindTransitionAsync(_invoice.Id, "Draft", "SUBMIT"));
    }

    [Fact]
    public async Task A_non_submittable_entity_gets_no_workflow()
    {
        await _workflow.CreateDefaultWorkflowAsync(_contact);

        Assert.Empty(await _workflow.GetStatesAsync(_contact.Id));
    }
}
