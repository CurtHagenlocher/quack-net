// Copyright (c) Curt Hagenlocher. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

namespace Quack;

public class QuackException : Exception
{
    public QuackException(string message)
        : base(message)
    {
    }

    public QuackException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    // DuckDB's exception type name for an error the server raised, such as
    // "Catalog", "Binder", "Constraint" or "Interrupt". Empty when the error
    // did not come from the server, or the server did not send one.
    public string ServerExceptionType { get; init; } = string.Empty;

    // Extra info DuckDB attached to the server error (for example
    // "error_subtype"). Empty when there is none.
    public IReadOnlyDictionary<string, string> ServerExtraInfo { get; init; } = new Dictionary<string, string>();

    // The server reported that its own database was invalidated by this
    // error. Neither this connection nor a reconnect will work until the
    // server is restarted.
    public bool ServerMustInvalidate { get; init; }
}
