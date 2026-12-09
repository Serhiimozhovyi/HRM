namespace Hrm.Platform.Domain;

/// <summary>Значення поля не потрапляє в аудит і логи (записується лише факт зміни).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class SensitiveAttribute : Attribute;
