namespace Aether.Abstractions;

public enum DocumentLifecycleState
{
    Draft = 0,
    Submitted = 1,
    InReview = 2,
    Approved = 3,
    Rejected = 4,
    Archived = 5,
}

[Flags]
public enum PermissionFlags
{
    None = 0,
    Read = 1 << 0,
    Create = 1 << 1,
    Write = 1 << 2,
    Delete = 1 << 3,
    Submit = 1 << 4,
    Approve = 1 << 5,
    ManageAcl = 1 << 6,
    Delegate = 1 << 7,
    Admin = 1 << 8,
    Full = Read | Create | Write | Delete | Submit | Approve | ManageAcl | Delegate | Admin,
}

public enum PrincipalKind
{
    Actor = 0,
    RoleMnemonic = 1,
}

public enum AccessRuleEffect
{
    Allow = 0,
    Deny = 1,
}

public enum AttributeDataType
{
    Text = 0,
    Integer = 1,
    Decimal = 2,
    Boolean = 3,
    Timestamp = 4,
    StringList = 5,
}

public enum ComparisonKind
{
    Equals = 0,
    NotEquals = 1,
    GreaterThan = 2,
    GreaterOrEqual = 3,
    LessThan = 4,
    LessOrEqual = 5,
    Contains = 6,
    InSet = 7,
}

public enum ApprovalStageKind
{
    SequentialSingle = 0,
    ParallelQuorum = 1,
    UnanimousPanel = 2,
}

public enum VoteOutcome
{
    Approve = 0,
    Reject = 1,
}

public enum OutboxDeliveryStatus
{
    Pending = 0,
    RetryScheduled = 1,
    Completed = 2,
    DeadLettered = 3,
}

public enum AuditCategory
{
    DocumentLifecycle = 0,
    SchemaGovernance = 1,
    AccessControl = 2,
    Delegation = 3,
    WorkflowDecision = 4,
    DownstreamIntegration = 5,
}
