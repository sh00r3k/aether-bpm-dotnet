using Aether.Abstractions;
using Aether.Ambient;
using Aether.Persistence;

namespace Aether.Workflow.Approval;

public interface IWorkflowBlueprintRegistry
{
    WorkflowBlueprint RegisterBlueprint(
        string blueprintCode,
        string schemaMnemonic,
        IReadOnlyList<ApprovalStageBlueprint> stages,
        Metadata.Abstractions.ConditionGroupSpec? submissionGuard = null,
        Metadata.Abstractions.ConditionGroupSpec? finalApprovalGuard = null);

    WorkflowBlueprint GetRequiredForSchema(string normalizedTenantId, string schemaMnemonic);
    WorkflowBlueprint? FindForSchema(string normalizedTenantId, string schemaMnemonic);
}

public sealed class WorkflowBlueprintRegistry : IWorkflowBlueprintRegistry
{
    private readonly IAmbientScopeManager _ambient;
    private readonly SnapshotTable<string, WorkflowBlueprint> _table;
    private readonly ISystemClock _clock;

    public WorkflowBlueprintRegistry(
        IAmbientScopeManager ambient,
        AetherTransactionalStore store,
        ISystemClock clock)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        ArgumentNullException.ThrowIfNull(store);
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _table = new SnapshotTable<string, WorkflowBlueprint>("workflow_blueprints", StringComparer.OrdinalIgnoreCase);
        store.RegisterAdditionalResource(_table);
    }

    public WorkflowBlueprint RegisterBlueprint(
        string blueprintCode,
        string schemaMnemonic,
        IReadOnlyList<ApprovalStageBlueprint> stages,
        Metadata.Abstractions.ConditionGroupSpec? submissionGuard = null,
        Metadata.Abstractions.ConditionGroupSpec? finalApprovalGuard = null)
    {
        var caller = _ambient.RequireCurrent();
        var cleanCode = MnemonicNormalizer.NormalizeMnemonic(blueprintCode, nameof(blueprintCode));
        var cleanSchema = MnemonicNormalizer.NormalizeMnemonic(schemaMnemonic, nameof(schemaMnemonic));

        if (stages is null || stages.Count == 0)
        {
            throw DomainException.SchemaValidation("Workflow blueprint must define at least one approval stage.");
        }

        var normalizedStages = new List<ApprovalStageBlueprint>(stages.Count);
        var stageCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < stages.Count; i++)
        {
            var st = stages[i];
            if (string.IsNullOrWhiteSpace(st.StageCode) || !stageCodes.Add(st.StageCode.Trim()))
            {
                throw DomainException.SchemaValidation($"Invalid or duplicate stage code '{st.StageCode}'.");
            }

            if (st.CandidateActorIds.Count == 0 && st.CandidateRoleMnemonics.Count == 0)
            {
                throw DomainException.SchemaValidation($"Stage '{st.StageCode}' must declare at least one candidate actor or role.");
            }

            if (st.QuorumCount < 1)
            {
                throw DomainException.SchemaValidation($"Stage '{st.StageCode}' QuorumCount must be >= 1.");
            }

            var cleanRoles = st.CandidateRoleMnemonics
                .Select(static r => MnemonicNormalizer.NormalizeMnemonic(r, "stageRole"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var cleanActors = st.CandidateActorIds
                .Where(static a => !string.IsNullOrWhiteSpace(a))
                .Select(static a => a.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            normalizedStages.Add(new ApprovalStageBlueprint(
                StageIndex: i,
                StageCode: st.StageCode.Trim(),
                Kind: st.Kind,
                CandidateActorIds: cleanActors,
                CandidateRoleMnemonics: cleanRoles,
                QuorumCount: st.QuorumCount,
                SlaTimeout: st.SlaTimeout,
                EscalationActorId: string.IsNullOrWhiteSpace(st.EscalationActorId) ? null : st.EscalationActorId.Trim(),
                ActivationCondition: st.ActivationCondition?.DeepClone(),
                CompletionGuardCondition: st.CompletionGuardCondition?.DeepClone(),
                RejectImmediatelyOnAnyDeny: st.RejectImmediatelyOnAnyDeny));
        }

        var lookupKey = AetherTransactionalStore.TenantScopedKey(caller.TenantId, cleanSchema);
        var existing = _table.Find(lookupKey);
        var blueprint = new WorkflowBlueprint(
            TenantId: caller.TenantId,
            BlueprintCode: cleanCode,
            SchemaMnemonic: cleanSchema,
            Stages: normalizedStages,
            SubmissionGuardCondition: submissionGuard?.DeepClone(),
            FinalApprovalGuardCondition: finalApprovalGuard?.DeepClone(),
            Version: (existing?.Version ?? 0) + 1,
            UpdatedAtUtc: _clock.UtcNow);

        _table.Upsert(lookupKey, blueprint);
        return blueprint.DeepClone();
    }

    public WorkflowBlueprint? FindForSchema(string normalizedTenantId, string schemaMnemonic)
    {
        var cleanSchema = MnemonicNormalizer.NormalizeMnemonic(schemaMnemonic);
        return _table.Find(AetherTransactionalStore.TenantScopedKey(normalizedTenantId, cleanSchema));
    }

    public WorkflowBlueprint GetRequiredForSchema(string normalizedTenantId, string schemaMnemonic) =>
        FindForSchema(normalizedTenantId, schemaMnemonic)
        ?? throw DomainException.NotFound("WorkflowBlueprint", schemaMnemonic);
}
