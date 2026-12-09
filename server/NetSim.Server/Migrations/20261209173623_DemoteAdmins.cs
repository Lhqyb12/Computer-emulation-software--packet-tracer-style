using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NetSim.Server.Migrations
{
    // Step 16.7: there is no admin account any more - the only admin is whoever runs the server (the dashboard).
    // This migration changes DATA, not the shape of the database: every account that was "Admin" becomes a normal
    // "User". It was created empty by "dotnet ef migrations add" (the model did not change) and the SQL was written by
    // hand. Keeping it as a migration (instead of editing the database by hand) means every copy of the database -
    // also a fresh one on another computer (step 56) - goes through exactly the same change
    /// <inheritdoc />
    public partial class DemoteAdmins : Migration
    {
        // Purpose:       Turns every "Admin" account into a normal "User".
        // Precondition:  receives migrationBuilder - collects the commands EF Core sends to the database.
        // Postcondition: returns nothing - after it runs, no row in Users has the role "Admin".
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Plain SQL: change the role of every admin row. The table and column names are in double quotes, the way
            // PostgreSQL needs names with capital letters
            migrationBuilder.Sql("UPDATE \"Users\" SET \"Role\" = 'User' WHERE \"Role\" = 'Admin';");
        }

        // Purpose:       Going back past this migration.
        // Precondition:  receives migrationBuilder.
        // Postcondition: returns nothing - and changes nothing: there is no way to know which users were admins
        //                before, and with no admin features left there is nothing an "Admin" role could be used for.
        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo (see Postcondition above)
        }
    }
}
