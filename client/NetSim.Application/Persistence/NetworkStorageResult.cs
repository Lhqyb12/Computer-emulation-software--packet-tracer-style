using System;   // DateTime, TimeSpan

namespace NetSim.Application.Persistence;   // the namespace = the "address" of the classes in this file; other files reach them with "using"

// The answer of the network store to one save or load (step 15).
// It lives in the Application layer, so it knows nothing about sockets or JSON messages - only what the rest of the
// program needs to know about how it went.
// "sealed record" = a small class that only holds values, and no other class can be built on it.
// Success            = the store did what was asked.
// Message            = why it failed (empty on success).
// IsConnectionProblem = the store could not be reached at all (as opposed to answering "no") - the autosave then
//                      shows "offline" and simply tries again later.
// NetworkJson        = a load: the saved network as JSON text, or null when this project has none yet. A save: null.
// SavedAtUtc         = when the network was stored, or null.
// RoundTrip          = how long the request took (the "response time").
public sealed record NetworkStorageResult(
    bool Success,
    string Message,
    bool IsConnectionProblem,
    string? NetworkJson,
    DateTime? SavedAtUtc,
    TimeSpan RoundTrip);