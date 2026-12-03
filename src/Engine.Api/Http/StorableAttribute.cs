using System.ComponentModel.DataAnnotations;
using Engine.Runtime.Commands;

namespace Engine.Api.Http;

/// <summary>
/// Validation: a string PostgreSQL can store (<see cref="StorableText.IsStorable"/>), so text that reaches SQL is
/// checked at the edge; null passes (<c>[Required]</c> says whether a value is needed).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class StorableAttribute()
    : ValidationAttribute("The {0} field holds a character that cannot be stored (U+0000 or half of a surrogate pair).")
{
    public override bool IsValid(object? value) => value is not string text || StorableText.IsStorable(text);
}
