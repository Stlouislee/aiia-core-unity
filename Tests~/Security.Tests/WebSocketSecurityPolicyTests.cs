using System;
using System.Net;
using LiveLink.Network;
using Xunit;

namespace LiveLink.Security.Tests
{
    public sealed class WebSocketSecurityPolicyTests
    {
        private static readonly string[] AllowedOrigin = { "https://tools.example.test" };

        [Fact]
        public void LoopbackAnonymous_RequiresExplicitDevelopmentCompatibility()
        {
            WebSocketHandshakeDecision allowed = LiveLinkWebSocketSecurity.Authorize(
                IPAddress.Loopback, null, null, null, true, null);
            Assert.True(allowed.IsAllowed);
            Assert.False(allowed.IsAuthenticated);
            Assert.Equal("loopback-anonymous", allowed.PrincipalId);

            WebSocketHandshakeDecision denied = LiveLinkWebSocketSecurity.Authorize(
                IPAddress.Loopback, null, null, null, false, null);
            Assert.False(denied.IsAllowed);
            Assert.Equal(401, denied.HttpStatusCode);
        }

        [Fact]
        public void RemoteWithoutCredential_IsDenied_EvenWithAllowedOrigin()
        {
            WebSocketHandshakeDecision decision = LiveLinkWebSocketSecurity.Authorize(
                IPAddress.Parse("192.0.2.10"),
                "https://tools.example.test",
                null,
                AllowedOrigin,
                true,
                credential => WebSocketAuthenticationResult.Authenticated("host-principal"));

            Assert.False(decision.IsAllowed);
            Assert.Equal(401, decision.HttpStatusCode);
        }

        [Fact]
        public void AllowedOrigin_IsNotAuthentication()
        {
            WebSocketHandshakeDecision decision = LiveLinkWebSocketSecurity.Authorize(
                IPAddress.Parse("192.0.2.10"),
                "https://tools.example.test",
                "Bearer invalid",
                AllowedOrigin,
                false,
                credential => WebSocketAuthenticationResult.Reject());

            Assert.False(decision.IsAllowed);
            Assert.Equal(401, decision.HttpStatusCode);
            Assert.False(decision.IsAuthenticated);
        }

        [Fact]
        public void OriginRejectedBeforeCredentialValidation()
        {
            bool validatorCalled = false;
            WebSocketHandshakeDecision decision = LiveLinkWebSocketSecurity.Authorize(
                IPAddress.Loopback,
                "https://attacker.example.test",
                "Bearer host-secret",
                AllowedOrigin,
                true,
                credential =>
                {
                    validatorCalled = true;
                    return WebSocketAuthenticationResult.Authenticated("should-not-run");
                });

            Assert.False(decision.IsAllowed);
            Assert.Equal(403, decision.HttpStatusCode);
            Assert.False(validatorCalled);
        }

        [Fact]
        public void ValidRemoteBearer_ReturnsHostSelectedPrincipal()
        {
            WebSocketHandshakeDecision decision = LiveLinkWebSocketSecurity.Authorize(
                IPAddress.Parse("2001:db8::1"),
                "https://tools.example.test:443",
                "bearer host-secret",
                AllowedOrigin,
                true,
                credential => credential == "host-secret"
                    ? WebSocketAuthenticationResult.Authenticated("  tenant/service  ")
                    : WebSocketAuthenticationResult.Reject());

            Assert.True(decision.IsAllowed);
            Assert.True(decision.IsAuthenticated);
            Assert.Equal("tenant/service", decision.PrincipalId);
        }

        [Fact]
        public void PresentedInvalidLoopbackCredential_DoesNotFallBackToAnonymous()
        {
            WebSocketHandshakeDecision decision = LiveLinkWebSocketSecurity.Authorize(
                IPAddress.Loopback,
                null,
                "Bearer wrong",
                null,
                true,
                credential => WebSocketAuthenticationResult.Reject());

            Assert.False(decision.IsAllowed);
            Assert.Equal(401, decision.HttpStatusCode);
        }

        [Theory]
        [InlineData("Basic host-secret")]
        [InlineData("Bearer")]
        [InlineData("Bearer ")]
        [InlineData("Bearer two tokens")]
        [InlineData("Bearer  trailing")]
        public void MalformedAuthorization_IsDenied(string authorization)
        {
            WebSocketHandshakeDecision decision = LiveLinkWebSocketSecurity.Authorize(
                IPAddress.Loopback,
                null,
                authorization,
                null,
                true,
                credential => WebSocketAuthenticationResult.Authenticated("unexpected"));

            Assert.False(decision.IsAllowed);
            Assert.Equal(401, decision.HttpStatusCode);
        }

        [Fact]
        public void MissingValidator_FailsClosedForPresentedCredential()
        {
            WebSocketHandshakeDecision decision = LiveLinkWebSocketSecurity.Authorize(
                IPAddress.Loopback, null, "Bearer anything", null, true, null);
            Assert.False(decision.IsAllowed);
            Assert.Equal(401, decision.HttpStatusCode);
        }

        [Fact]
        public void ValidatorException_FailsClosedAndDoesNotExposeCredential()
        {
            WebSocketHandshakeDecision decision = LiveLinkWebSocketSecurity.Authorize(
                IPAddress.Loopback,
                null,
                "Bearer sensitive-token",
                null,
                true,
                credential => throw new InvalidOperationException("host database unavailable"));

            Assert.False(decision.IsAllowed);
            Assert.Equal(401, decision.HttpStatusCode);
            Assert.DoesNotContain("sensitive-token", decision.Error, StringComparison.Ordinal);
            Assert.DoesNotContain("database", decision.Error, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("*")]
        [InlineData("null")]
        [InlineData("https://tools.example.test/path")]
        [InlineData("https://tools.example.test?query=1")]
        [InlineData("https://user@tools.example.test")]
        [InlineData("file:///tmp/origin")]
        public void UnsafeOriginValues_AreNotAccepted(string origin)
        {
            Assert.False(LiveLinkWebSocketSecurity.IsOriginAllowed(origin, new[] { "*" }));
        }

        [Fact]
        public void OriginComparison_NormalizesOnlySchemeHostAndEffectivePort()
        {
            Assert.True(LiveLinkWebSocketSecurity.IsOriginAllowed(
                "HTTPS://TOOLS.EXAMPLE.TEST:443",
                new[] { "https://tools.example.test/" }));
            Assert.False(LiveLinkWebSocketSecurity.IsOriginAllowed(
                "https://tools.example.test:444",
                new[] { "https://tools.example.test" }));
        }

        [Fact]
        public void Ipv4MappedLoopback_IsRecognizedAsLoopback()
        {
            Assert.True(LiveLinkWebSocketSecurity.IsLoopback(
                IPAddress.Parse("::ffff:127.0.0.1")));
        }
    }
}
