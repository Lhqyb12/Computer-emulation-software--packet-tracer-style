using Microsoft.EntityFrameworkCore;  // FirstOrDefaultAsync / ToListAsync - asynchronous DB queries
using NetSim.Server.Data;             // AppDbContext
using NetSim.Server.Dtos;             // AuthResponse

namespace NetSim.Server.Services;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Deleting a user account. Since step 16.7 only the server dashboard calls it - the client has no admin screen and
// the protocol has no "delete-user" message, so this can only be done by whoever sits at the server
public class UserService
{
    // The connection to the database
    private readonly AppDbContext _db;

    // Records security events (here: who deleted whom)
    private readonly SecurityLog _security;

    // Purpose: Builds the user service.
    // Input:   db - the database; security - the security event log.
    // Output:  none (a constructor) - a new UserService.
    // The constructor. Dependency injection passes in the two objects
    public UserService(AppDbContext db, SecurityLog security)
    {
        _db = db;
        _security = security;   // keep the security log
    }

    // Purpose: Deletes one user and logs it.
    // Input:   id - the user to delete; deletedBy - who deleted, as text for the security log.
    // Output:  an AuthResponse: Success = true if the user was deleted, otherwise false with the reason.
    // Since step 16.7 there is one caller only: the server dashboard. (The old "an admin may not delete themselves"
    // check is gone with the admin account - the dashboard is not a user, so it has no account of its own to protect.)
    // Deleting a user also deletes their projects, networks and classes (cascade delete in the database)
    public async Task<AuthResponse> DeleteAsync(int id, string deletedBy)
    {
        // Find the user to delete. null = no user has this id
        var target = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
        if (target is null)   // no user with this id
            return new AuthResponse { Success = false, Message = "User not found." };   // fail: no such user

        // Mark the row for deletion...
        _db.Users.Remove(target);

        // ...and run the DELETE statement
        await _db.SaveChangesAsync();

        // A deleted account leaves no trace in the Users table - this row is the only record of who
        // deleted whom, and when
        await _security.RecordAsync("User deleted", target.Email, $"Deleted by {deletedBy}");

        // The user was deleted
        return new AuthResponse { Success = true, Message = "User deleted." };
    }
}
