namespace MaterialFinderStudio.ViewModels.Tasks;

public class TaskListItemVm
{
    public Guid Id { get; set; }

    public string Topic { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }
}
