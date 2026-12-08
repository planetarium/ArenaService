using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using ArenaService.Shared.Models.Enums;
using Libplanet.Crypto;

namespace ArenaService.Shared.Models;

/// <summary>
/// An agent or avatar that operators have banned from the arena through the back office API.
/// Together with the <c>ArenaBan</c> settings it makes up the ban list
/// (<see cref="Services.ArenaBanList"/>); banning an agent bans its avatar slots as well.
/// <para>
/// There is one row per <see cref="Kind"/> and <see cref="Address"/>. Lifting a ban does not
/// delete the row but sets <see cref="RemovedAt"/> and <see cref="RemovedBy"/>; banning the
/// address again clears them and records the new ban's reason, author and time.
/// </para>
/// </summary>
[Table("arena_bans")]
public class ArenaBan
{
    [Key]
    public int Id { get; set; }

    [Required]
    public ArenaBanKind Kind { get; set; }

    [Required]
    [StringLength(40, MinimumLength = 40)]
    public Address Address { get; set; }

    public string? Reason { get; set; }

    public string? CreatedBy { get; set; }

    [Required]
    [Column(TypeName = "timestamptz")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>When the ban was lifted, or null while it is in force.</summary>
    [Column(TypeName = "timestamptz")]
    public DateTime? RemovedAt { get; set; }

    public string? RemovedBy { get; set; }
}
