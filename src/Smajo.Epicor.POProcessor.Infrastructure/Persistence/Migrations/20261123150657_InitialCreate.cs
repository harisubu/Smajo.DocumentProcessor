using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Phase 1 baseline: creates only the application schema. Tables are introduced in later phases.
            migrationBuilder.EnsureSchema(name: "po_processor");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The schema is intentionally not dropped, so rolling back cannot delete objects created outside EF.
        }
    }
}
