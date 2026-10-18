import { describe, expect, it } from 'vitest';
import type { AvailableTable } from './api';
import { matchTableNames } from './tableNames';

const table = (schema: string, name: string): AvailableTable => ({ schema, name, fullName: `${schema}.${name}`, rowCount: 0, rowCountKnown: true, columnCount: 0, documented: false });
const tables = [table('dbo', 'Orders'), table('dbo', 'Customers'), table('sales', 'Customers'), table('sales', 'Invoices')];

describe('matchTableNames', () => {
  it('matches schema.table and unique bare names, case-insensitively', () => {
    expect(matchTableNames('DBO.orders\ninvoices', tables)).toEqual({ matched: ['dbo.Orders', 'sales.Invoices'], unmatched: [] });
  });

  it('accepts brackets, quotes and several separators, without duplicates', () => {
    expect(matchTableNames('[dbo].[Orders], "sales"."Invoices"; dbo.Orders\tOrders', tables).matched).toEqual(['dbo.Orders', 'sales.Invoices']);
  });

  it('reports unknown and ambiguous names', () => {
    expect(matchTableNames('Customers, dbo.Missing', tables)).toEqual({ matched: [], unmatched: ['Customers (in 2 schemas)', 'dbo.Missing'] });
  });
});
