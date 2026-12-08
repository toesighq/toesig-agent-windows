using System.Net.Http;
using System.Security.Authentication;

namespace Toesig.Agent.Core.Transport;

/// <summary>Why the agent's own check refused a server's certificate, if it did (W35-S22-AC11, as the Mac's W18-S7-AC2).</summary>
public enum CertificateRefusal
{
    /// <summary>The check refused nothing: it accepted the certificate, or was never asked.</summary>
    None,

    /// <summary>The chain did not validate: an expired certificate, a wrong name or an authority this computer does not trust.</summary>
    NotTrusted,

    /// <summary>The chain validated and no key on it was one this copy of Toesig was set up for.</summary>
    NotPinned,

    /// <summary>Only an authority's key matched, and the certificate could not be shown not revoked.</summary>
    NotShownUnrevoked,
}

/// <summary>How a connection that could not be made secure failed, which decides what a parent is sent to do about it.</summary>
public enum HandshakeFailure
{
    /// <summary>The agent's own check refused the certificate: expired, untrusted or revoked.</summary>
    CertificateNotAccepted,

    /// <summary>The certificate was valid and was not the school's server this copy was set up for.</summary>
    ServerNotRecognised,

    /// <summary>The handshake failed below the agent's own check, which refused nothing.</summary>
    ConnectionNotSetUp,
}

/// <summary>
/// The last verdict of the agent's own check on one handler's handshakes (W35-S22-AC11). .NET reports a certificate the check refused and
/// a handshake that failed for any other reason as the same error, so the check writes down here why it refused, and a caller that makes
/// one request at a time, as setup does, forgets the verdict before each request and reads it when one fails. A verdict is never a reason
/// to connect: it only chooses which sentence says why the connection was not made.
/// </summary>
public sealed class HandshakeVerdicts
{
    private int _last;

    /// <summary>Why the check last refused, or <see cref="CertificateRefusal.None"/> when it has not since <see cref="Forget"/>.</summary>
    public CertificateRefusal Last => (CertificateRefusal)Volatile.Read(ref _last);

    /// <summary>Forgets the last verdict, before a request whose failure is to be told apart.</summary>
    public void Forget() => Volatile.Write(ref _last, (int)CertificateRefusal.None);

    internal void Record(CertificateRefusal refusal) => Volatile.Write(ref _last, (int)refusal);

    /// <summary>
    /// How a request that failed making its connection secure failed: a refusal the check wrote down says which; none written means the
    /// handshake failed below the check. With no verdicts kept (null), only a failure .NET reports as an authentication failure is taken
    /// as the certificate's, and anything else as the connection's.
    /// </summary>
    public static HandshakeFailure Of(HttpRequestException error, HandshakeVerdicts? verdicts)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (verdicts is null)
        {
            return error.InnerException is AuthenticationException ? HandshakeFailure.CertificateNotAccepted : HandshakeFailure.ConnectionNotSetUp;
        }

        return verdicts.Last switch
        {
            CertificateRefusal.NotPinned => HandshakeFailure.ServerNotRecognised,
            CertificateRefusal.NotTrusted or CertificateRefusal.NotShownUnrevoked => HandshakeFailure.CertificateNotAccepted,
            _ => HandshakeFailure.ConnectionNotSetUp,
        };
    }
}
