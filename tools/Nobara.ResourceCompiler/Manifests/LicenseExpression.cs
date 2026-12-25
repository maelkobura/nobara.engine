// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

// This file is also compiled into Nobara.Sdk (netstandard2.0), which reads
// module.nobara with the same code. Keep it free of newer APIs.

using System;

namespace Nobara.ResourceCompiler.Manifests;

/// <summary>
/// Checks the syntax of SPDX license expressions. Identifiers are not compared
/// with the SPDX list, so that a new license never needs a new compiler.
/// References to other SPDX documents (<c>DocumentRef-</c>) are not accepted:
/// a module has none, and NuGet refuses them.
/// </summary>
internal static class LicenseExpression
{
    private const string LicenseRefPrefix = "LicenseRef-";

    /// <summary>What the tokens read so far allow next.</summary>
    private enum State
    {
        /// <summary>A license or an opening parenthesis must follow.</summary>
        Operand,

        /// <summary>A single license was read: <c>WITH</c> may follow, as well as what <see cref="Complete"/> allows.</summary>
        License,

        /// <summary>The identifier of an exception must follow.</summary>
        Exception,

        /// <summary>An operand is complete: <c>AND</c>, <c>OR</c>, a closing parenthesis, or the end may follow.</summary>
        Complete,
    }

    /// <summary>Checks a trimmed, non-empty expression; <paramref name="error"/> is empty when it is valid.</summary>
    public static bool TryCheck(string text, out string error)
    {
        // The parentheses only need a counter: the grammar is checked without
        // recursion, so that deep nesting cannot overflow the stack.
        int depth = 0;
        int position = 0;
        string previous = string.Empty;
        State state = State.Operand;
        error = string.Empty;

        while (true)
        {
            string token = NextToken(text, ref position);
            if (token.Length == 0)
            {
                break;
            }

            if (state == State.Operand)
            {
                if (token == "(")
                {
                    depth++;
                }
                else if (token == ")" || IsOperator(token))
                {
                    error = $"'{token}' appears where a license is expected";
                }
                else
                {
                    error = CheckLicense(token);
                    state = State.License;
                }
            }
            else if (state == State.Exception)
            {
                if (token == "(" || token == ")" || IsOperator(token))
                {
                    error = $"'{token}' appears where a license exception is expected";
                }
                else if (!IsIdentifier(token, 0, token.Length))
                {
                    error = $"'{token}' is not a valid license exception identifier";
                }

                state = State.Complete;
            }
            else if (token == ")")
            {
                depth--;
                state = State.Complete;
                if (depth < 0)
                {
                    error = "')' has no matching '('";
                }
            }
            else if (token == "AND" || token == "OR")
            {
                state = State.Operand;
            }
            else if (token == "WITH")
            {
                if (state != State.License)
                {
                    error = $"'WITH' must follow a single license, not '{previous}'";
                }

                state = State.Exception;
            }
            else if (IsOperator(token.ToUpperInvariant()))
            {
                error = $"the operator '{token}' must be in uppercase";
            }
            else
            {
                string operators = state == State.License && token != "(" ? "AND, OR, or WITH" : "AND or OR";
                error = $"'{token}' follows '{previous}' without {operators}";
            }

            if (error.Length > 0)
            {
                return false;
            }

            previous = token;
        }

        if (state == State.Operand || state == State.Exception)
        {
            string missing = state == State.Operand ? "a license" : "a license exception";
            error = previous.Length == 0 ? "the expression is empty" : $"{missing} is missing after '{previous}'";
        }
        else if (depth > 0)
        {
            error = "'(' has no matching ')'";
        }

        return error.Length == 0;
    }

    /// <summary>Reads a parenthesis or a run of other characters; returns an empty string at the end.</summary>
    private static string NextToken(string text, ref int position)
    {
        while (position < text.Length && char.IsWhiteSpace(text[position]))
        {
            position++;
        }

        int start = position;
        while (position < text.Length && !char.IsWhiteSpace(text[position]))
        {
            bool parenthesis = text[position] == '(' || text[position] == ')';
            if (parenthesis && position > start)
            {
                break;
            }

            position++;
            if (parenthesis)
            {
                break;
            }
        }

        return text.Substring(start, position - start);
    }

    /// <summary>Gets the problem of a license identifier, or an empty string.</summary>
    private static string CheckLicense(string token)
    {
        if (token.StartsWith(LicenseRefPrefix, StringComparison.Ordinal))
        {
            return IsIdentifier(token, LicenseRefPrefix.Length, token.Length) ? string.Empty : $"'{token}' is not a valid license reference";
        }

        int end = token[token.Length - 1] == '+' ? token.Length - 1 : token.Length;
        return IsIdentifier(token, 0, end) ? string.Empty : $"'{token}' is not a valid license identifier";
    }

    private static bool IsOperator(string token) => token == "AND" || token == "OR" || token == "WITH";

    /// <summary>Tells whether a non-empty part of the text holds only ASCII letters, digits, dots, and hyphens.</summary>
    private static bool IsIdentifier(string text, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            char c = text[i];
            bool valid = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '-';
            if (!valid)
            {
                return false;
            }
        }

        return end > start;
    }
}
