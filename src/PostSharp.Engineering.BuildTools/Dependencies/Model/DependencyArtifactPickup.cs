// Copyright (c) SharpCrafters s.r.o. See the LICENSE.md file in the root directory of this repository root for details.

namespace PostSharp.Engineering.BuildTools.Dependencies.Model;

/// <summary>
/// Specifies how a referenced dependency's artifacts should be picked up by the consumer's CI build.
/// </summary>
public enum DependencyArtifactPickup
{
    /// <summary>
    /// Default: a TeamCity snapshot dependency is generated, chaining the producer's build before the consumer's.
    /// The consumer always builds against artifacts from a freshly-built (or reused) producer build.
    /// </summary>
    Snapshot,

    /// <summary>
    /// Only an artifact dependency is generated, with <c>buildRule = lastSuccessful()</c>. The producer is not
    /// chained as a snapshot dependency. Use this when the producer is a frozen / released line and the consumer
    /// only wants the last published artifacts.
    /// </summary>
    /// <remarks>
    /// The transitive dependencies of the producer are also taken from their own last successful build, which is not
    /// necessarily the build that the producer was built against.
    /// </remarks>
    LastSuccessful,

    /// <summary>
    /// The last successful build of the producer, together with the builds of its transitive dependencies that this
    /// build was built against. A snapshot dependency with <c>reuseBuilds = ReuseBuilds.SUCCESSFUL</c> and
    /// <c>synchronizeRevisions = false</c> is generated for the producer, so that TeamCity reuses its last successful
    /// build instead of triggering a new one, and brings that build's chain into the consumer's chain. The transitive
    /// dependencies of the producer get <see cref="FromChain"/>.
    /// </summary>
    /// <remarks>
    /// Use this instead of <see cref="LastSuccessful"/> when the consumer must not trigger builds of the producer but
    /// the artifacts of the producer and of its dependencies must be consistent: with <see cref="LastSuccessful"/>,
    /// the producer can come from a build that was made against an older build of a transitive dependency than the
    /// one the consumer downloads, and the restore of the consumer then fails on a missing package version.
    /// </remarks>
    LastSuccessfulChain,

    /// <summary>
    /// Only an artifact dependency is generated, with the default build rule of TeamCity (<c>sameChainOrLastFinished</c>).
    /// It takes the build that another dependency brings into the consumer's chain. This is the pickup of the
    /// transitive dependencies of a <see cref="LastSuccessfulChain"/> dependency. Declare it explicitly on a direct
    /// dependency that is also a transitive dependency of a <see cref="LastSuccessfulChain"/> dependency.
    /// </summary>
    /// <remarks>
    /// A snapshot dependency of its own would be wrong here: TeamCity allows one build per build configuration in a
    /// chain, so a snapshot dependency on a newer build of the transitive dependency would make the last successful
    /// build of the <see cref="LastSuccessfulChain"/> dependency unsuitable and trigger a new build of it.
    /// </remarks>
    FromChain
}
