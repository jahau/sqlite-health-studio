using Microsoft.Data.Sqlite;

namespace SqliteHealthStudio.DevTools;

/// <summary>
/// Builds examples/demo.sqlite: a small, entirely synthetic lending-library database. Names are generated
/// ("Member 0001"), e-mail addresses use the reserved example.invalid domain, and every value is derived from a row
/// number, so rebuilding gives the same content. It deliberately contains things the inspector reports: foreign key
/// violations, a duplicate and a prefix index, a foreign key without an index, tables without primary keys and free pages.
/// </summary>
internal static class DemoDatabase
{
    public const string Sql = """
        PRAGMA journal_mode=DELETE;
        PRAGMA page_size=4096;
        PRAGMA foreign_keys=OFF;
        PRAGMA user_version=3;
        PRAGMA application_id=1397244740;

        CREATE TABLE branches (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL UNIQUE,
            opened_on TEXT
        );
        CREATE TABLE members (
            id INTEGER PRIMARY KEY,
            display_name TEXT NOT NULL,
            email TEXT UNIQUE,
            home_branch_id INTEGER REFERENCES branches(id),
            joined_on TEXT NOT NULL
        );
        CREATE INDEX members_home_branch ON members(home_branch_id);
        CREATE TABLE books (
            isbn TEXT PRIMARY KEY,
            title TEXT NOT NULL,
            author TEXT NOT NULL,
            branch_id INTEGER NOT NULL REFERENCES branches(id),
            published INTEGER
        ) WITHOUT ROWID;
        CREATE INDEX books_branch ON books(branch_id);
        CREATE INDEX books_title ON books(title);
        CREATE INDEX books_title_author ON books(title, author);
        CREATE TABLE loans (
            id INTEGER PRIMARY KEY,
            member_id INTEGER NOT NULL REFERENCES members(id),
            isbn TEXT NOT NULL REFERENCES books(isbn),
            loaned_on TEXT NOT NULL,
            returned_on TEXT
        );
        CREATE INDEX loans_member ON loans(member_id);
        CREATE INDEX loans_by_member ON loans(member_id);
        CREATE TABLE audit_events (
            at TEXT NOT NULL,
            kind TEXT NOT NULL,
            detail TEXT
        );
        CREATE TABLE import_staging (
            id INTEGER PRIMARY KEY,
            payload BLOB
        );
        CREATE VIEW open_loans AS SELECT * FROM loans WHERE returned_on IS NULL;
        CREATE TRIGGER loans_return_after_loan BEFORE UPDATE OF returned_on ON loans
            WHEN NEW.returned_on < OLD.loaned_on BEGIN SELECT RAISE(ABORT, 'return before loan'); END;

        INSERT INTO branches (id, name, opened_on) VALUES
            (1, 'Central', '1998-04-01'), (2, 'Harbour', '2004-09-15'), (3, 'Hillside', '2012-01-10'), (4, 'Riverside', '2019-06-03');

        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 1000)
        INSERT INTO members (id, display_name, email, home_branch_id, joined_on)
        SELECT i, printf('Member %04d', i), printf('member%04d@example.invalid', i), 1 + i % 4,
               date('2015-01-01', printf('+%d days', i * 2))
        FROM n;

        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 2500)
        INSERT INTO books (isbn, title, author, branch_id, published)
        SELECT printf('978-0-%06d-%d', i, i % 10), printf('Synthetic Title %04d', i % 1800), printf('Author %03d', i % 300),
               1 + i % 4, 1950 + i % 75
        FROM n;

        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 6000)
        INSERT INTO loans (id, member_id, isbn, loaned_on, returned_on)
        SELECT i, 1 + (i * 7) % 1000, printf('978-0-%06d-%d', 1 + (i * 13) % 2500, (1 + (i * 13) % 2500) % 10),
               date('2023-01-01', printf('+%d days', i % 700)),
               CASE WHEN i % 9 = 0 THEN NULL ELSE date('2023-01-01', printf('+%d days', i % 700 + 14)) END
        FROM n;

        -- Loans that point at members who do not exist (foreign key violations).
        INSERT INTO loans (id, member_id, isbn, loaned_on) VALUES
            (6001, 1001, '978-0-000001-1', '2024-05-01'),
            (6002, 1002, '978-0-000002-2', '2024-05-02'),
            (6003, 1003, '978-0-000003-3', '2024-05-03');

        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 10500)
        INSERT INTO audit_events (at, kind, detail)
        SELECT datetime('2024-01-01', printf('+%d minutes', i * 17)),
               CASE i % 4 WHEN 0 THEN 'loan' WHEN 1 THEN 'return' WHEN 2 THEN 'renewal' ELSE 'login' END,
               printf('event %05d', i)
        FROM n;

        -- A finished import leaves free pages behind.
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 200)
        INSERT INTO import_staging (id, payload) SELECT i, zeroblob(4000) FROM n;
        DELETE FROM import_staging;
        """;

    /// <summary>
    /// The demo schema as a hypothetical next release might change it, for examples/demo-next.sqlite. Schema only, no rows.
    /// Compared with demo.sqlite it adds, removes and changes tables, columns, defaults, NOT NULL, a primary key, indexes
    /// (one partial), a UNIQUE constraint, foreign key actions and views, and keeps the trigger.
    /// </summary>
    public const string NextSql = """
        PRAGMA journal_mode=DELETE;
        PRAGMA page_size=4096;
        PRAGMA user_version=4;
        PRAGMA application_id=1397244740;

        CREATE TABLE branches (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL UNIQUE,
            opened_on TEXT,
            phone TEXT
        );
        CREATE TABLE members (
            id INTEGER PRIMARY KEY,
            display_name TEXT NOT NULL,
            email TEXT NOT NULL UNIQUE,
            home_branch_id INTEGER REFERENCES branches(id) ON DELETE SET NULL,
            joined_on TEXT NOT NULL,
            status TEXT NOT NULL DEFAULT 'active'
        );
        CREATE INDEX members_home_branch ON members(home_branch_id);
        CREATE TABLE books (
            isbn TEXT PRIMARY KEY,
            title TEXT NOT NULL,
            author TEXT NOT NULL,
            branch_id INTEGER NOT NULL REFERENCES branches(id),
            published TEXT
        ) WITHOUT ROWID;
        CREATE INDEX books_branch ON books(branch_id);
        CREATE INDEX books_title_author ON books(title, author);
        CREATE TABLE loans (
            id INTEGER PRIMARY KEY,
            member_id INTEGER NOT NULL REFERENCES members(id) ON DELETE CASCADE,
            isbn TEXT NOT NULL REFERENCES books(isbn),
            loaned_on TEXT NOT NULL,
            due_on TEXT NOT NULL DEFAULT (date('now', '+21 days')),
            returned_on TEXT
        );
        CREATE INDEX loans_member ON loans(member_id);
        CREATE INDEX loans_isbn ON loans(isbn);
        CREATE INDEX loans_open ON loans(member_id) WHERE returned_on IS NULL;
        CREATE TABLE audit_events (
            id INTEGER PRIMARY KEY,
            at TEXT NOT NULL,
            kind TEXT NOT NULL,
            detail TEXT
        );
        CREATE INDEX audit_events_at ON audit_events(at);
        CREATE TABLE reservations (
            id INTEGER PRIMARY KEY,
            member_id INTEGER NOT NULL REFERENCES members(id),
            isbn TEXT NOT NULL REFERENCES books(isbn),
            reserved_on TEXT NOT NULL,
            UNIQUE (member_id, isbn)
        );
        CREATE VIEW open_loans AS SELECT id, member_id, isbn, loaned_on, due_on FROM loans WHERE returned_on IS NULL;
        CREATE VIEW overdue_loans AS SELECT id, member_id, isbn, due_on FROM loans WHERE returned_on IS NULL AND due_on < date('now');
        CREATE TRIGGER loans_return_after_loan BEFORE UPDATE OF returned_on ON loans
            WHEN NEW.returned_on < OLD.loaned_on BEGIN SELECT RAISE(ABORT, 'return before loan'); END;
        """;

    public static void Build(string path) => Build(path, Sql);

    public static void BuildNext(string path) => Build(path, NextSql);

    private static void Build(string path, string sql)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" })
        {
            File.Delete(full + suffix);
        }

        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = full, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
    }
}
