using System.ComponentModel.DataAnnotations;

namespace MaterialFinderStudio.ViewModels.Tasks;

public class TaskCreateVm
{
    [Required]
    [StringLength(200)]
    [Display(Name = "Topic (Name)")]
    public string Topic { get; set; } = string.Empty;

    [StringLength(2000)]
    [Display(Name = "Description for prompt generation")]
    public string? Notes { get; set; }
}
