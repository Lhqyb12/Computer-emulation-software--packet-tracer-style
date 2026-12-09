using MailKit.Net.Smtp;                    // SmtpClient - talks to a mail server
using MailKit.Security;                    // SecureSocketOptions - how the connection to the mail server is encrypted
using MimeKit;                             // MimeMessage, MailboxAddress, TextPart - the parts of an email
using Microsoft.Extensions.Configuration;  // IConfiguration - the server's settings

namespace NetSim.Server.Services;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// Sends real emails through SMTP - a thin wrapper around MailKit, so that the rest of the code (AuthService)
// doesn't need to know anything about SMTP/MailKit itself, only to call SendAsync
public class EmailSender
{
    // The server's settings; the mail server's address, user name and password are read from here
    private readonly IConfiguration _config;

    // Purpose: Builds the email sender.
    // Input:   config - the server's settings (the mail server's details are read from it).
    // Output:  none (a constructor) - a new EmailSender.
    // The constructor. Dependency injection passes in the settings
    public EmailSender(IConfiguration config)
    {
        _config = config;
    }

    // Purpose: Connects to the mail server and sends one plain-text email.
    // Input:   toEmail - the address to send to; subject - the title; body - the text.
    // Output:  nothing (a Task). Throws if the email could not be sent.
    // Sends one plain-text email.
    // toEmail = the address to send to, subject = the title of the email, body = its text
    public async Task SendAsync(string toEmail, string subject, string body)
    {
        // Step 16.9: read the mail settings once, and stop with a clear message if one is missing. Before, a missing
        // setting reached MailKit as null and failed deep inside it (and the build warned about it 4 times)
        string fromEmail = Setting("Smtp:FromEmail");
        string host = Setting("Smtp:Host");
        string username = Setting("Smtp:Username");
        string password = Setting("Smtp:Password");

        // The port must be a number. "out int port" = TryParse puts the number there when the text is one
        if (!int.TryParse(Setting("Smtp:Port"), out int port))
            throw new InvalidOperationException("The mail setting Smtp:Port is not a number.");

        // An empty email
        var message = new MimeMessage();

        // Who the email is from: a display name and an address, both taken from the settings.
        // "??" = if no display name is configured, use "NetSim"
        message.From.Add(new MailboxAddress(_config["Smtp:FromName"] ?? "NetSim", fromEmail));

        // Who the email goes to. Parse turns the text into an address object (and throws if it is not an address)
        message.To.Add(MailboxAddress.Parse(toEmail));

        // The title of the email
        message.Subject = subject;

        // The content: "plain" = simple text, not HTML
        message.Body = new TextPart("plain") { Text = body };

        // The object that talks to the mail server. "using var" = it is closed automatically when the method ends
        using var client = new SmtpClient();

        // Connect to the mail server, with the host and port from the settings. StartTls = switch to an encrypted
        // connection right after connecting, so the password and the email do not travel as readable text
        await client.ConnectAsync(host, port, SecureSocketOptions.StartTls);

        // Log in to the mail server with our user name and password
        await client.AuthenticateAsync(username, password);

        // Hand the email to the mail server
        await client.SendAsync(message);

        // Say goodbye to the mail server properly (true = send the "quit" command first) and disconnect
        await client.DisconnectAsync(true);
    }

    // Purpose:       Reads one mail setting that must exist (step 16.9).
    // Precondition:  receives name - the setting's name, e.g. "Smtp:Host".
    // Postcondition: returns its value. Throws InvalidOperationException with the setting's NAME (never a value) when it
    //                is missing or empty - AuthService already catches a failed email and writes it to the security log.
    private string Setting(string name) =>
        string.IsNullOrWhiteSpace(_config[name])
            ? throw new InvalidOperationException($"The mail setting {name} is missing (set it with dotnet user-secrets).")
            : _config[name]!;
}
