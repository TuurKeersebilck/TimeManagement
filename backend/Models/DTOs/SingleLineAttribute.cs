using System.ComponentModel.DataAnnotations;

namespace TimeManagementBackend.Models.DTOs;

/// <summary>
/// No line breaks, tabs or other control characters. For names: they end up in the payroll CSV and in
/// emails, where a line break could pass for a new row.
/// </summary>
public sealed class SingleLineAttribute() : RegularExpressionAttribute(@"[^\p{Cc}\p{Zl}\p{Zp}]*");
