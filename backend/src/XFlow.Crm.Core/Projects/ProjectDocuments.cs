namespace XFlow.Crm.Core.Projects;

/// <summary>Fixed document types of a deployment project (prj.ProjectDocuments.DocType).</summary>
public static class ProjectDocumentTypes
{
    public static readonly string[] All =
    {
        "CONTRACT", "APPENDIX", "SURVEY", "BRD", "DESIGN", "MEETING_MINUTES", "TRAINING_MINUTES", "SAMPLE_DATA", "IMPORT_FILE",
        "USER_GUIDE", "ACCEPTANCE", "HANDOVER", "OTHER"
    };
    public static bool IsValid(string? s) => s is not null && All.Contains(s);
}

/// <summary>Who may see a project document: the project team only, or also the customer through the portal.</summary>
public static class ProjectDocumentVisibility
{
    public const string Internal = "INTERNAL", Customer = "CUSTOMER";
}
