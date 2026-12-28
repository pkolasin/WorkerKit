# WorkerKit.Soap

WorkerKit.Soap provides small WCF client helpers for a WorkerKit connector that calls a SOAP service:

- `SoapChannel.CreateBasicHttpBinding` builds a `BasicHttpBinding` from an absolute endpoint and a timeout
- `SoapChannel.AbortUnlessCompleted` aborts a channel that was not closed

Generated service contracts stay in the connector. This package does not contain a generated client. The [VIES sample](https://github.com/pkolasin/WorkerKit/tree/main/samples/Vies) shows a SOAP client inside a WorkerKit host.

## Documentation

- Host package: [WorkerKit.Hosting](https://github.com/pkolasin/WorkerKit/blob/main/src/WorkerKit.Hosting/README.md)
- Agent index: [llms.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms.txt), full reference: [llms-full.txt](https://github.com/pkolasin/WorkerKit/blob/main/llms-full.txt)

Repository: https://github.com/pkolasin/WorkerKit
