using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Veterans.Migrations;

/// <summary>
/// Дев'ять офіційних джерел AI-моніторингу з BRD (БВ-1). Лише коли джерел ще немає: відповідальний міг завести свої.
/// </summary>
public partial class DefaultMonitoringSources : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        insert into veterans.source (id, name, url, kind, domains, active, created_at)
        select gen_random_uuid(), s.name, s.url, s.kind, array[s.domain], true, now()
        from (values
            ('Мінветеранів', 'https://mva.gov.ua', 'site', 'mva.gov.ua'),
            ('Ветеран PRO', 'https://veteranpro.gov.ua', 'site', 'veteranpro.gov.ua'),
            ('Український ветеранський фонд', 'https://veteranfund.com.ua', 'site', 'veteranfund.com.ua'),
            ('НСЗУ', 'https://nszu.gov.ua', 'site', 'nszu.gov.ua'),
            ('МОЗ України', 'https://moz.gov.ua', 'site', 'moz.gov.ua'),
            ('Юридична сотня', 'https://legal100.org.ua', 'site', 'legal100.org.ua'),
            ('Принцип', 'https://pryncyp.org', 'site', 'pryncyp.org'),
            ('Український ветеранський фонд у Facebook', 'https://www.facebook.com/veteranfundua', 'facebook', 'facebook.com'),
            ('Мінветеранів у Facebook', 'https://www.facebook.com/mva.gov.ua', 'facebook', 'facebook.com')
        ) as s(name, url, kind, domain)
        where not exists (select 1 from veterans.source);
        """);

    /// <summary>Дані лишаються: джерела могли змінити, і на них посилаються знахідки.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) { }
}
