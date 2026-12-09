using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hrm.Modules.Files.Migrations
{
    /// <inheritdoc />
    public partial class FileRowSecurity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // RLS на метаданих файлів (SDR-0001, п. 1): permissive-політика лишає доступ ролям застосунку як був, а restrictive-
            // політику для hrm_public (лише owner_module = 'CandidatePortal') щоразу видає Hrm.Migrator (PublicRoleGrants).
            // Власник таблиці (роль мігратора) RLS не підлягає.
            migrationBuilder.Sql("alter table files.file enable row level security;");
            migrationBuilder.Sql(@"do $$ begin
  if not exists (select 1 from pg_policies where schemaname = 'files' and tablename = 'file' and policyname = 'file_all') then
    create policy file_all on files.file using (true) with check (true);
  end if;
end $$;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("drop policy if exists file_hrm_public_candidate_portal on files.file;");
            migrationBuilder.Sql("drop policy if exists file_all on files.file;");
            migrationBuilder.Sql("alter table files.file disable row level security;");
        }
    }
}
