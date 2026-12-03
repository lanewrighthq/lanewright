using System.Data.Common;

namespace Engine.Integration.Tests.Api.Infrastructure;

/// <summary>A database failure whose <see cref="DbException.IsTransient"/> the test decides.</summary>
public sealed class FakeDbException(bool isTransient) : DbException("Host=db;Password=secret: the database says no")
{
    public override bool IsTransient => isTransient;
}
