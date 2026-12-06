using System;
using System.Collections.Generic;
using System.Net;

namespace LiveLink.Network
{
    /// <summary>
    /// Result returned by a host-supplied WebSocket bearer credential validator.
    /// Credentials are never persisted by LiveLink.
    /// </summary>
    public sealed class WebSocketAuthenticationResult
    {
        public bool IsAuthenticated { get; private set; }
        public string PrincipalId { get; private set; }

        private WebSocketAuthenticationResult(bool isAuthenticated, string principalId)
        {
            IsAuthenticated = isAuthenticated;
            PrincipalId = principalId;
        }

        public static WebSocketAuthenticationResult Authenticated(string principalId)
        {
            if (string.IsNullOrWhiteSpace(principalId))
            {
                throw new ArgumentException("An authenticated principal id is required.", nameof(principalId));
            }

            return new WebSocketAuthenticationResult(true, principalId.Trim());
        }

        public static WebSocketAuthenticationResult Reject()
        {
            return new WebSocketAuthenticationResult(false, null);
        }
    }

    /// <summary>Protocol-neutral result of authenticating and authorizing a WS upgrade.</summary>
    public sealed class WebSocketHandshakeDecision
    {
        public bool IsAllowed { get; internal set; }
        public bool IsAuthenticated { get; internal set; }
        public string PrincipalId { get; internal set; }
        public int HttpStatusCode { get; internal set; }
        public string Error { get; internal set; }

        internal static WebSocketHandshakeDecision Allow(
            bool isAuthenticated,
            string principalId)
        {
            return new WebSocketHandshakeDecision
            {
                IsAllowed = true,
                IsAuthenticated = isAuthenticated,
                PrincipalId = principalId
            };
        }

        internal static WebSocketHandshakeDecision Deny(int statusCode, string error)
        {
            return new WebSocketHandshakeDecision
            {
                IsAllowed = false,
                HttpStatusCode = statusCode,
                Error = error
            };
        }
    }

    /// <summary>
    /// Origin checks and host-injected bearer authentication for WebSocket upgrades.
    /// Origin is a browser isolation boundary, not an authentication credential.
    /// </summary>
    public static class LiveLinkWebSocketSecurity
    {
        public static WebSocketHandshakeDecision Authorize(
            IPAddress remoteAddress,
            string originHeader,
            string authorizationHeader,
            IEnumerable<string> allowedOrigins,
            bool allowUnauthenticatedLoopback,
            Func<string, WebSocketAuthenticationResult> credentialValidator)
        {
            if (!IsOriginAllowed(originHeader, allowedOrigins))
            {
                return WebSocketHandshakeDecision.Deny(403, "WebSocket Origin is not allowed.");
            }

            bool isLoopback = IsLoopback(remoteAddress);
            if (string.IsNullOrWhiteSpace(authorizationHeader))
            {
                if (isLoopback && allowUnauthenticatedLoopback)
                {
                    return WebSocketHandshakeDecision.Allow(false, "loopback-anonymous");
                }

                return WebSocketHandshakeDecision.Deny(401, "WebSocket bearer authentication is required.");
            }

            string credential;
            if (!TryGetBearerCredential(authorizationHeader, out credential) || credentialValidator == null)
            {
                return WebSocketHandshakeDecision.Deny(401, "WebSocket bearer authentication failed.");
            }

            try
            {
                WebSocketAuthenticationResult result = credentialValidator(credential);
                if (result == null || !result.IsAuthenticated || string.IsNullOrWhiteSpace(result.PrincipalId))
                {
                    return WebSocketHandshakeDecision.Deny(401, "WebSocket bearer authentication failed.");
                }

                return WebSocketHandshakeDecision.Allow(true, result.PrincipalId);
            }
            catch
            {
                // A host validator failure is indistinguishable from invalid credentials to a peer.
                return WebSocketHandshakeDecision.Deny(401, "WebSocket bearer authentication failed.");
            }
        }

        public static bool IsOriginAllowed(string originHeader, IEnumerable<string> allowedOrigins)
        {
            // Native clients commonly omit Origin. Its absence is not a bypass for authentication.
            if (string.IsNullOrWhiteSpace(originHeader)) return true;

            string origin;
            if (!TryNormalizeOrigin(originHeader, out origin) || allowedOrigins == null) return false;
            foreach (string configuredOrigin in allowedOrigins)
            {
                string allowed;
                if (TryNormalizeOrigin(configuredOrigin, out allowed) &&
                    string.Equals(origin, allowed, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsLoopback(IPAddress address)
        {
            if (address == null) return false;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            return IPAddress.IsLoopback(address);
        }

        private static bool TryGetBearerCredential(string authorizationHeader, out string credential)
        {
            credential = null;
            const string scheme = "Bearer ";
            if (authorizationHeader == null ||
                !authorizationHeader.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            credential = authorizationHeader.Substring(scheme.Length);
            if (credential.Length == 0 || !string.Equals(credential, credential.Trim(), StringComparison.Ordinal))
            {
                credential = null;
                return false;
            }

            for (int i = 0; i < credential.Length; i++)
            {
                if (char.IsWhiteSpace(credential[i]))
                {
                    credential = null;
                    return false;
                }
            }

            return true;
        }

        private static bool TryNormalizeOrigin(string value, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(value)) return false;

            Uri uri;
            if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(uri.UserInfo) ||
                !string.IsNullOrEmpty(uri.Query) ||
                !string.IsNullOrEmpty(uri.Fragment) ||
                (uri.AbsolutePath != "/" && uri.AbsolutePath != string.Empty))
            {
                return false;
            }

            normalized = uri.Scheme.ToLowerInvariant() + "://" +
                uri.Host.ToLowerInvariant() + ":" + uri.Port;
            return true;
        }
    }
}
