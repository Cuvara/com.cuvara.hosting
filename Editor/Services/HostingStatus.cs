#nullable enable
using System;
using System.Collections.Generic;
using Cuvara.Hosting.Models;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// An immutable snapshot of the selected tenant and stack, as returned by
    /// <see cref="HostingSession.RefreshStatusAsync"/>. A member is <see langword="null"/> (or empty for
    /// <see cref="Stacks"/>) when nothing is selected or the server has no value for it.
    /// </summary>
    public sealed class HostingStatus
    {
        public HostingStatus(Tenant? tenant, IReadOnlyList<Stack>? stacks, Stack? selectedStack,
            StackHealth? stackHealth, RepositoryConnection? repository, DateTimeOffset refreshedAt)
        {
            Tenant = tenant;
            Stacks = stacks ?? Array.Empty<Stack>();
            SelectedStack = selectedStack;
            StackHealth = stackHealth;
            Repository = repository;
            RefreshedAt = refreshedAt;
        }

        /// <summary>The selected tenant; null when no tenant is selected.</summary>
        public Tenant? Tenant { get; }

        /// <summary>All stacks of the selected tenant; empty when no tenant is selected.</summary>
        public IReadOnlyList<Stack> Stacks { get; }

        /// <summary>The selected stack; null when none is selected or it is not in <see cref="Stacks"/>.</summary>
        public Stack? SelectedStack { get; }

        /// <summary>Health of the selected stack; null when no stack is selected.</summary>
        public StackHealth? StackHealth { get; }

        /// <summary>The game logic deployed on the selected stack; null when nothing is deployed or no stack is selected.</summary>
        public DeployedGameLogic? DeployedGameLogic => SelectedStack?.DeployedGameLogic;

        /// <summary>The tenant's repository connection; null when the tenant has none or no tenant is selected.</summary>
        public RepositoryConnection? Repository { get; }

        /// <summary>When the snapshot was taken.</summary>
        public DateTimeOffset RefreshedAt { get; }

        public override string ToString() => "HostingStatus { Tenant=" + (Tenant?.Id ?? "<none>") +
            ", Stacks=" + Stacks.Count + ", SelectedStack=" + (SelectedStack?.Id ?? "<none>") + " }";
    }
}
