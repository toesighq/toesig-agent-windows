using Toesig.Agent.Tests;

var h = new Harness("toesig agent for windows");

HarnessSelfTests.Run(h);
ProtocolVersionTests.Run(h);

int code = h.Finish();

// A recorded failure fails the run even if the harness's own verdict were broken, which the positive control can report
// but not enforce.
return h.FailureCount > 0 ? 1 : code;
