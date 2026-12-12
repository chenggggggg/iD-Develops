using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iD_Develops.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProductCreationRequestKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CreationRequestKey",
                table: "CatalogProducts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CatalogProducts_CreationRequestKey",
                table: "CatalogProducts",
                column: "CreationRequestKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CatalogProducts_CreationRequestKey",
                table: "CatalogProducts");

            migrationBuilder.DropColumn(
                name: "CreationRequestKey",
                table: "CatalogProducts");
        }
    }
}
