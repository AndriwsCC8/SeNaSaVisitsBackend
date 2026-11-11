using Microsoft.Data.SqlClient;

namespace SeNaSaVisits.Infrastructure.Persistence;

public interface ISqlConnectionFactory
{
    SqlConnection CreateConnection();
}
