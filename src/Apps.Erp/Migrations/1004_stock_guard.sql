-- Optimistic lock for stock postings (Apps.Erp.Accounting.StockGuard): one version per item + warehouse or source
-- document. A posting commits only when the versions it read before calculating balances are unchanged.
CREATE TABLE erp_stock_guard (
	tenant_id   text    NOT NULL,
	guard_key   text    NOT NULL,
	version     bigint  NOT NULL DEFAULT 1,
	PRIMARY KEY (tenant_id, guard_key)
);
