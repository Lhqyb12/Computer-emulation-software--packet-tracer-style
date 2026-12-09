using System;                      // Exception, DateTime
using System.Collections.Generic;  // List<T>
using System.Threading.Tasks;      // Task, async/await
using System.Text.Json;            // JsonSerializer - JSON text <-> C# objects



namespace NetSim.App.Services;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// The shape of the JSON the server sends back (matches AuthResponse on the server)
public class AuthResult
{
    // true = the action succeeded, false = it failed
    public bool Success { get; set; }

    // The text to show the user ("Wrong email or password", "Account created"...)
    public string Message { get; set; } = string.Empty;

    // "User" or "Admin" - filled after a successful login
    public string Role { get; set; } = string.Empty;

    // The JWT - filled after a successful login; sent back with the admin requests
    public string Token { get; set; } = string.Empty;

    // The user's email - filled after a Google sign-in, where the user did not type it
    public string Email { get; set; } = string.Empty;

    // True when the server refused a login only because the email was never verified
    public bool NeedsVerification { get; set; }



}

// One row in the user management table - matches UserSummaryDto on the server side
public class UserSummaryDto
{
    public int Id { get; set; }                           // the user's id in the database
    public string Username { get; set; } = string.Empty;  // the display name
    public string Email { get; set; } = string.Empty;     // the email address
    public DateTime CreatedAt { get; set; }               // when the account was created (UTC)
    public DateTime? LastLoginAt { get; set; }            // the last sign-in (UTC), or null if never
    public string Role { get; set; } = string.Empty;      // "User" or "Admin"
}

// The answer to "get-users" - matches UsersResponse on the server
public class UsersResult
{
    public bool Success { get; set; }                        // true = the list was read
    public string Message { get; set; } = string.Empty;      // the reason, when it failed
    public List<UserSummaryDto> Users { get; set; } = new(); // the users; an empty list by default, never null
}



// Talks to NetSim.Server over our own encrypted TCP socket. Every public method here is one action
// the client can ask the server for; the view models call these and never touch the socket themselves
public class AuthApiClient
{


    // Each of the next seven methods builds one message and sends it:
    // the first argument is the message type, the second is its data.
    // "new { username, email, password }" = a small nameless object with these three fields, which becomes
    // the JSON { "username": "...", "email": "...", "password": "..." }.
    // "=>" = a one-line method that returns the Task that SendAsync returns

    // Purpose: Asks the server to create a new account.
    // Input:   username, email, password - what the user typed on the register screen.
    // Output:  an AuthResult - Success and the Message to show (never throws).
    // Creates a new account
    public Task<AuthResult> RegisterAsync(string username, string email, string password) =>
        SendAsync("register", new { username, email, password });



    // Purpose: Asks the server to sign the user in with an email and a password.
    // Input:   email, password - what the user typed on the login screen.
    // Output:  an AuthResult - on success it holds the Role and the JWT Token; NeedsVerification if the email is not verified.
    // Signs in with an email and a password
    public Task<AuthResult> LoginAsync(string email, string password) =>
        SendAsync("login", new { email, password });


    // Purpose: Asks the server to email a password reset code.
    // Input:   email - the account's email address.
    // Output:  an AuthResult with the Message to show.
    // Asks the server to email a password reset code
    public Task<AuthResult> ForgotPasswordAsync(string email) =>
        SendAsync("forgot-password", new { email });


    // Purpose: Sends the reset code and the new password so the server can change the password.
    // Input:   email - the account; code - the code from the email; newPassword - the new password.
    // Output:  an AuthResult - Success and the Message to show.
    // Sends the reset code together with the new password
    public Task<AuthResult> ResetPasswordAsync(string email, string code, string newPassword) =>
        SendAsync("reset-password", new { email, code, newPassword });


    // Purpose: Asks the server to sign the user in with a Google ID token.
    // Input:   idToken - the token GoogleSignInService got from Google.
    // Output:  an AuthResult - on success it holds the Role, the Token and the user's Email.
    // Signs in with the ID token that Google gave us (see GoogleSignInService)
    public Task<AuthResult> GoogleLoginAsync(string idToken) =>
        SendAsync("google-login", new { idToken });



    // Purpose: Sends the email verification code to the server to confirm a new account.
    // Input:   email - the new account's email; code - the code the user typed.
    // Output:  an AuthResult - Success and the Message to show.
    // Sends the email verification code a new user typed
    public Task<AuthResult> VerifyEmailAsync(string email, string code) =>
        SendAsync("verify-email", new { email, code });


    // Purpose: Asks the server to send a new email verification code.
    // Input:   email - the account's email address.
    // Output:  an AuthResult with the Message to show.
    // Asks the server to email a new verification code
    public Task<AuthResult> ResendVerificationAsync(string email) =>
        SendAsync("resend-verification", new { email });

    // Purpose: Asks the server for the list of all users (admin only).
    // Input:   token - the admin's JWT from login.
    // Output:  the list of users, or null if the server refused or could not be reached.
    // The admin actions send the JWT from login inside the message, so the server knows who is asking.
    // Returns the list of all users, or null if it could not be loaded
    public async Task<List<UserSummaryDto>?> GetUsersAsync(string token)
    {
        // Sending or reading the answer can fail, so it runs inside "try"
        try
        {
            // "new { }" = an empty data object: this action needs no details
            string replyJson = await SendRawAsync("get-users", new { }, token);

            // JSON text -> UsersResult object
            var result = JsonSerializer.Deserialize<UsersResult>(replyJson, JsonOptions);

            // null tells the screen "could not load" - a refusal by the server or a broken answer.
            // "result is { Success: true }" = result is not null and its Success field is true
            return result is { Success: true } ? result.Users : null;
        }
        // The server could not be reached, or its answer was not valid JSON
        catch (Exception)
        {
            return null;
        }
    }

    // Purpose: Asks the server to delete one user (admin only).
    // Input:   id - the id of the user to delete; token - the admin's JWT.
    // Output:  true if the user was deleted, otherwise false.
    // Asks the server to delete one user. Returns true if the user was deleted
    public async Task<bool> DeleteUserAsync(int id, string token)
    {
        // Send the id of the user to delete, together with the admin's token
        AuthResult result = await SendAsync("delete-user", new { id }, token);
        return result.Success;   // true = the user was deleted
    }

    
    // Purpose: Asks the server for the signed-in user's own projects.
    // Input:   token - the user's JWT from login (the server reads who is asking from it).
    // Output:  a ProjectListResult - Success and the projects, or Success = false with the reason (never throws).
    public async Task<ProjectListResult> GetProjectsAsync(string token)
    {
        // Sending or reading the answer can fail, so it runs inside "try"
        try
        {
            // An empty data object: the token alone says whose projects to send
            string replyJson = await SendRawAsync("get-projects", new { }, token);

            // JSON text -> ProjectListResult object
            var result = JsonSerializer.Deserialize<ProjectListResult>(replyJson, JsonOptions);

            // "??" = if the answer was the JSON word "null", return a failed result instead
            return result ?? new ProjectListResult { Success = false, Message = "No response from server." };
        }
        // The server could not be reached, or its answer was not valid JSON
        catch (Exception)
        {
            return new ProjectListResult { Success = false, Message = "Could not reach the server. Is it running?" };
        }
    }

    // Purpose: Asks the server to create or update one of the user's projects.
    // Input:   project - the project to store; token - the user's JWT.
    // Output:  a ProjectResult - Success and the project as stored, or Success = false with the reason (never throws).
    public async Task<ProjectResult> SaveProjectAsync(ProjectDto project, string token)
    {
        // Sending or reading the answer can fail, so it runs inside "try"
        try
        {
            // The project itself is the data of the message
            string replyJson = await SendRawAsync("save-project", project, token);

            // JSON text -> ProjectResult object
            var result = JsonSerializer.Deserialize<ProjectResult>(replyJson, JsonOptions);

            // "??" = if the answer was the JSON word "null", return a failed result instead
            return result ?? new ProjectResult { Success = false, Message = "No response from server." };
        }
        // The server could not be reached, or its answer was not valid JSON
        catch (Exception)
        {
            return new ProjectResult { Success = false, Message = "Could not reach the server. Is it running?" };
        }
    }

    // Purpose: Asks the server for both halves of the Classes screen.
    // Input:   token - the user's JWT (the server reads who is asking from it).
    // Output:  a ClassroomListResult - Success and the two lists, or Success = false with the reason (never throws).
    public async Task<ClassroomListResult> GetClassroomsAsync(string token)
    {
        // Sending or reading the answer can fail, so it runs inside "try"
        try
        {
            // An empty data object: the token alone says whose classes to send
            string replyJson = await SendRawAsync("get-classrooms", new { }, token);

            // JSON text -> ClassroomListResult object
            var result = JsonSerializer.Deserialize<ClassroomListResult>(replyJson, JsonOptions);

            // "??" = if the answer was the JSON word "null", return a failed result instead
            return result ?? new ClassroomListResult { Success = false, Message = "No response from server." };
        }
        // The server could not be reached, or its answer was not valid JSON
        catch (Exception)
        {
            return new ClassroomListResult { Success = false, Message = "Could not reach the server. Is it running?" };
        }
    }

    // Purpose: Asks the server to create a class; the signed-in user becomes its teacher.
    // Input:   name - the class name; token - the user's JWT.
    // Output:  a ClassroomResult - Success and the new class (with its code), or the reason (never throws).
    // "new { name }" becomes { "name": "..." } - the shape of CreateClassroomRequest on the server
    public Task<ClassroomResult> CreateClassroomAsync(string name, string token) =>
        SendClassroomActionAsync("create-classroom", new { name }, token);

    // Purpose: Asks the server to add the signed-in user as a student to the class with this code.
    // Input:   joinCode - the code the student typed; token - the user's JWT.
    // Output:  a ClassroomResult - Success and the class, or the reason (never throws).
    public Task<ClassroomResult> JoinClassroomAsync(string joinCode, string token) =>
        SendClassroomActionAsync("join-classroom", new { joinCode }, token);

    // Purpose: Asks the server to take the signed-in user out of a class.
    // Input:   id - the class's id; token - the user's JWT.
    // Output:  a ClassroomResult - Success, or the reason (never throws).
    public Task<ClassroomResult> LeaveClassroomAsync(Guid id, string token) =>
        SendClassroomActionAsync("leave-classroom", new { id }, token);

    // Purpose: Asks the server to remove a student from a class (only its teacher may).
    // Input:   classroomId - the class; studentEmail - the student; token - the teacher's JWT.
    // Output:  a ClassroomResult - Success, or the reason (never throws).
    public Task<ClassroomResult> RemoveStudentAsync(Guid classroomId, string studentEmail, string token) =>
        SendClassroomActionAsync("remove-student", new { classroomId, studentEmail }, token);

    // Purpose: Asks the server to delete a class (only its teacher may).
    // Input:   id - the class's id; token - the teacher's JWT.
    // Output:  a ClassroomResult - Success, or the reason (never throws).
    public Task<ClassroomResult> DeleteClassroomAsync(Guid id, string token) =>
        SendClassroomActionAsync("delete-classroom", new { id }, token);

    // Purpose: Sends one class action and reads the answer - shared by the five methods above, which
    //          differ only in the message type and the data.
    // Input:   type - the message type; data - the action's fields; token - the user's JWT.
    // Output:  a ClassroomResult; any error becomes a failed result with a message (never throws).
    private async Task<ClassroomResult> SendClassroomActionAsync(string type, object data, string token)
    {
        // Sending or reading the answer can fail, so it runs inside "try"
        try
        {
            // Send the message and get the answer as JSON text
            string replyJson = await SendRawAsync(type, data, token);

            // JSON text -> ClassroomResult object
            var result = JsonSerializer.Deserialize<ClassroomResult>(replyJson, JsonOptions);

            // "??" = if the answer was the JSON word "null", return a failed result instead
            return result ?? new ClassroomResult { Success = false, Message = "No response from server." };
        }
        // The server could not be reached, or its answer was not valid JSON
        catch (Exception)
        {
            return new ClassroomResult { Success = false, Message = "Could not reach the server. Is it running?" };
        }
    }

    // Purpose: Asks the server to delete one of the user's projects.
    // Input:   id - the project's id; token - the user's JWT.
    // Output:  a ProjectResult - Success, or Success = false with the reason (never throws).
    public async Task<ProjectResult> DeleteProjectAsync(Guid id, string token)
    {
        // Sending or reading the answer can fail, so it runs inside "try"
        try
        {
            // "new { id }" becomes { "id": "..." } - the shape of DeleteProjectRequest on the server
            string replyJson = await SendRawAsync("delete-project", new { id }, token);

            // JSON text -> ProjectResult object
            var result = JsonSerializer.Deserialize<ProjectResult>(replyJson, JsonOptions);

            // "??" = if the answer was the JSON word "null", return a failed result instead
            return result ?? new ProjectResult { Success = false, Message = "No response from server." };
        }
        // The server could not be reached, or its answer was not valid JSON
        catch (Exception)
        {
            return new ProjectResult { Success = false, Message = "Could not reach the server. Is it running?" };
        }
    }

    // ----- The network of a project (step 15) -----

    // Purpose:       Asks the server to store the whole network of one project (step 15).
    // Precondition:  receives projectId - the project; networkJson - the network as JSON text (from NetworkJson.ToJson,
    //                step 13); token - the user's JWT (the server reads who is saving from it).
    // Postcondition: returns a NetworkResult - Success + SavedAtUtc, or Success = false with the reason. Never throws:
    //                when the server can't be reached even after 3 tries, IsConnectionProblem is true.
    //                Safe to try again by itself: saving the same network twice gives the same result
    public Task<NetworkResult> SaveNetworkAsync(Guid projectId, string networkJson, string token) =>
        SendNetworkRequestAsync("save-network", new { projectId, networkJson }, token);

    // Purpose:       Asks the server for the saved network of one project (step 15).
    // Precondition:  receives projectId - the project; token - the user's JWT.
    // Postcondition: returns a NetworkResult - Success + NetworkJson (null when nothing was saved yet), or
    //                Success = false with the reason. Never throws; IsConnectionProblem as above.
    //                Safe to try again by itself: reading does not change anything
    public Task<NetworkResult> GetNetworkAsync(Guid projectId, string token) =>
        SendNetworkRequestAsync("get-network", new { projectId }, token);

    // ----- Noticing that the session ended (step 16.6) -----

    // The exact answer the server gives to a request whose token is no longer accepted: the user signed in on another
    // computer (that ends this session - the project's policy), the password was reset, or the 8 hours are over
    public const string NotAuthorizedMessage = "Not authorized.";

    // Raised when an answer from the server says the session has ended. "static" = one event for the whole program,
    // because many separate AuthApiClient objects send requests (projects, classes, networks, the autosave...), and the
    // main window must hear about it from any of them.
    // CAREFUL: it may be raised on ANY thread (the autosave's too) - whoever listens moves to the UI thread itself
    public static event Action? SessionEnded;

    // Purpose:       Looks at one answer from the server, and raises SessionEnded when it says "Not authorized." (step 16.6).
    // Precondition:  receives replyJson - the server's answer as JSON text (any text - it is checked here).
    // Postcondition: returns nothing. SessionEnded was raised when the answer is { "success": false, "message":
    //                "Not authorized." }. Never throws - an answer that is not valid JSON is simply ignored here.
    private static void CheckForEndedSession(string replyJson)
    {
        try
        {
            // Read only the two fields we need, without building a whole result object
            using var document = JsonDocument.Parse(replyJson);
            var root = document.RootElement;

            // An object with "success": false and "message": "Not authorized." - the server's answer to an ended session
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False
                && root.TryGetProperty("message", out var message) && message.GetString() == NotAuthorizedMessage)
            {
                // Tell whoever listens (the main window). "?." = only when someone listens
                SessionEnded?.Invoke();
            }
        }
        catch (JsonException)
        {
            // Not valid JSON - the method that sent the request reports that itself
        }
    }

    // Purpose:       Sends one network request WITH retry, and turns the answer into a NetworkResult (step 15).
    // Precondition:  receives type - "save-network" or "get-network"; data - the message data; token - the user's JWT.
    // Postcondition: returns the server's answer, with RoundTrip and Attempts filled in; or a failed result with
    //                IsConnectionProblem = true when the server could not be reached. Never throws
    private async Task<NetworkResult> SendNetworkRequestAsync(string type, object data, string token)
    {
        // Sending or reading the answer can fail, so it runs inside "try"
        try
        {
            // Object -> JSON text: { "type": "save-network", "token": "...", "data": { "projectId": "...", ... } }
            string requestJson = JsonSerializer.Serialize(new { type, token, data }, JsonOptions);

            // Send it - with up to 3 tries, because both network requests are safe to repeat (step 15.1)
            SocketReply reply = await _socket.SendWithRetryAsync(requestJson);

            // Step 16.6: did the server say this session has ended? (then the main window goes back to sign-in)
            CheckForEndedSession(reply.Text);

            // JSON text -> NetworkResult object. "??" = if the answer was the JSON word "null", use a failed result
            var result = JsonSerializer.Deserialize<NetworkResult>(reply.Text, JsonOptions)
                ?? new NetworkResult { Success = false, Message = "No response from server." };

            // Add what only the client knows: how long it took, and how many tries
            result.RoundTrip = reply.RoundTrip;
            result.Attempts = reply.Attempts;

            // Hand it back
            return result;
        }
        // The server could not be reached even after all the tries (down, no network, no answer in time)
        catch (Exception ex) when (ex is TimeoutException or System.Net.Sockets.SocketException or System.IO.IOException)
        {
            return new NetworkResult
            {
                Success = false,
                IsConnectionProblem = true,                                           // not "no" - no answer at all
                Message = "Could not reach the server. Your work will be saved when it is back."
            };
        }
        // Anything else (e.g. an answer that is not valid JSON)
        catch (Exception)
        {
            return new NetworkResult { Success = false, Message = "The server's answer could not be read." };
        }
    }



    // Our own socket connection to the server (see SocketClient.cs)
    private readonly SocketClient _socket = new();

    // Same JSON options as the server's MessageRouter: camelCase names, reading ignores letter case
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    // Purpose: Wraps an action into one JSON request, sends it and returns the raw answer.
    // Input:   type - the action name; data - the action's fields; token - the JWT (optional, empty before login).
    // Output:  the server's answer as JSON text. Throws if the server cannot be reached.
    // Builds one request message, sends it over the socket and returns the server's answer as JSON text.
    // type = which action ("login"), data = the fields of that action, token = the JWT (empty before login)
    private async Task<string> SendRawAsync(string type, object data, string token = "")
    {
        // Object -> JSON text:  { "type": "login", "token": "", "data": { "email": "...", "password": "..." } }
        string requestJson = JsonSerializer.Serialize(new { type, token, data }, JsonOptions);

        // Connect, encrypt, send, and wait for the answer
        string reply = await _socket.SendTextAsync(requestJson);

        // Step 16.6: did the server say this session has ended? Every request except the network ones passes through
        // here (sign-in, projects, classes, users), so this one line covers all of them
        CheckForEndedSession(reply);

        // Hand the answer to the method that asked
        return reply;
    }

    // Purpose: Sends one action and turns the answer into an AuthResult.
    // Input:   type - the action name; data - the action's fields; token - the JWT (optional).
    // Output:  an AuthResult; any error becomes a failed result with a message (never throws).
    // For the actions whose answer has the usual shape (success, message, role, token...)
    private async Task<AuthResult> SendAsync(string type, object data, string token = "")
    {
        // The server may be down, so this runs inside "try"
        try
        {
            // Send the message and get the answer as JSON text
            string replyJson = await SendRawAsync(type, data, token);


            // JSON text -> AuthResult object
            var result = JsonSerializer.Deserialize<AuthResult>(replyJson, JsonOptions);

            // "??" = if the answer was the JSON word "null", return a failed result instead of null
            return result ?? new AuthResult { Success = false, Message = "No response from server." };
        }
        // Any error on the way (no connection, a broken answer...) becomes a failed result with a
        // message the screen can show, so the view models never have to catch exceptions themselves
        catch (Exception)
        {
            return new AuthResult { Success = false, Message = "Could not reach the server. Is it running?" };
        }
    }




}
