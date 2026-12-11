namespace Hrm.Platform.Domain;

/// <summary>Помилка з кодом модуля й повідомленням для користувача (українською).</summary>
public class AppException(
    string code, string message, int status = StatusCodes.Status422UnprocessableEntity,
    IReadOnlyDictionary<string, object?>? extensions = null)
    : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;

    /// <summary>Додаткові поля ProblemDetails (напр. <c>existingCandidateId</c>): лише id, коди й числа, без персональних даних.</summary>
    public IReadOnlyDictionary<string, object?>? Extensions { get; } = extensions;

    /// <summary>Якщо задано, обробник винятків додає заголовок <c>Retry-After</c> (секунди): для 409 «ще виконується».</summary>
    public int? RetryAfterSeconds { get; init; }
}

public sealed class NotFoundException(string code, string message)
    : AppException(code, message, StatusCodes.Status404NotFound);

public sealed class ForbiddenException(string message = "Недостатньо прав для цієї дії.")
    : AppException("forbidden", message, StatusCodes.Status403Forbidden);
