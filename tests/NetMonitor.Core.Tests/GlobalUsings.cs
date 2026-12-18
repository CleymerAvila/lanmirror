global using Xunit;

// Demo-mode tests temporarily flip a process-wide override that changes what
// the guarded Core entry points return (adapters, discovery, ping, sniffer);
// run the suite serially so no other test can observe that window.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
