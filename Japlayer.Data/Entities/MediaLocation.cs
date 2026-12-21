namespace Japlayer.Data.Entities;

public partial class MediaLocation
{
    public string MediaId { get; set; } = null!;

    public int Scene { get; set; }

    public string Hostname { get; set; } = null!;

    public string Path { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public int? DurationSeconds { get; set; }

    public int? VrProjectionType { get; set; }

    public int? VrStereoLayout { get; set; }

    public int? VrEyeSelection { get; set; }

    public virtual Media Media { get; set; } = null!;
}
