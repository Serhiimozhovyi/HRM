namespace Hrm.Platform.Persistence;

/// <summary>
/// Ідемпотентний SQL ролей і грантів, який Hrm.Migrator виконує після міграцій при кожному запуску (SDR-0001, п. 1).
/// На відміну від міграції (раз за життя БД), скрипт повертає гранти до матриці, якщо їх змінили вручну чи роль з'явилася
/// пізніше (DBA створив її після першого деплою). Модуль реєструє свій скрипт як singleton.
/// </summary>
public sealed record DatabaseGrants(string Name, string Sql);
