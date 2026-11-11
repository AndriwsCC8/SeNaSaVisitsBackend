using System.Data;
using Microsoft.Data.SqlClient;
using SeNaSaVisits.Infrastructure.Persistence;

namespace SeNaSaVisits.UnitTests.Infrastructure;

public sealed class SqlPersistenceContractTests
{
    [Theory]
    [InlineData("BRANCH", "Branch")]
    [InlineData("GLOBAL", "Global")]
    public void PermissionScopeMappingAcceptsOnlyStorageCodes(string stored, string expected)
    {
        Assert.Equal(expected, SqlMappings.PermissionScope(stored).ToString());
    }

    [Theory]
    [InlineData("ALLOW", "Allow")]
    [InlineData("DENY", "Deny")]
    public void PermissionEffectMappingAcceptsOnlyStorageCodes(string stored, string expected)
    {
        Assert.Equal(expected, SqlMappings.PermissionEffect(stored).ToString());
    }

    [Theory]
    [InlineData("ACTIVE", "Active")]
    [InlineData("ENDED", "Ended")]
    [InlineData("CANCELLED", "Cancelled")]
    public void AssignmentStatusMappingAcceptsOnlyStorageCodes(string stored, string expected)
    {
        Assert.Equal(expected, SqlMappings.AssignmentStatus(stored).ToString());
    }

    [Fact]
    public void CommandBindsParametersWithoutConcatenatingValues()
    {
        using var connection = new SqlConnection("Server=localhost;Database=Test;Integrated Security=True");
        using var command = SqlExecution.Command(connection, null,
            "SELECT id FROM users WHERE username = @username AND is_active = @active;",
            SqlExecution.Parameter("@username", SqlDbType.NVarChar, "value'; DROP TABLE users;--", 80),
            SqlExecution.Parameter("@active", SqlDbType.Bit, true));

        Assert.Equal(2, command.Parameters.Count);
        Assert.Equal("@username", command.Parameters[0].ParameterName);
        Assert.Equal(SqlDbType.NVarChar, command.Parameters[0].SqlDbType);
        Assert.Equal("value'; DROP TABLE users;--", command.Parameters[0].Value);
        Assert.Equal(SqlDbType.Bit, command.Parameters[1].SqlDbType);
        Assert.DoesNotContain("value'; DROP", command.CommandText, StringComparison.Ordinal);
    }

    [Fact]
    public void CloneParametersCreatesIndependentParameterInstances()
    {
        var original = SqlExecution.Parameter("@value", SqlDbType.NVarChar, "value", 80);

        var clone = Assert.Single(SqlExecution.CloneParameters([original]));

        Assert.NotSame(original, clone);
        Assert.Equal(original.ParameterName, clone.ParameterName);
        Assert.Equal(original.SqlDbType, clone.SqlDbType);
        Assert.Equal(original.Size, clone.Size);
        Assert.Equal(original.Value, clone.Value);
    }
}
