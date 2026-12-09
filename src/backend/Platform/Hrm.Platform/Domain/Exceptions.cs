namespace Hrm.Platform.Domain;

/// <summary>Помилка з кодом модуля й повідомленням для користувача (українською).</summary>
public class AppException(string code, string message, int status = StatusCodes.Status422UnprocessableEntity)
    : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}

public sealed class NotFoundException(string code, string message)
    : AppException(code, message, StatusCodes.Status404NotFound);

public sealed class ForbiddenException(string message = "Недостатньо прав для цієї дії.")
    : AppException("forbidden", message, StatusCodes.Status403Forbidden);
