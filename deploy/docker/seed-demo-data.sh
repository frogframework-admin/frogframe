#!/bin/sh
set -eu

# Seed all sample ERP, HR/HCM, onboarding/offboarding, KPI catalog, and dashboard data once for demo environments.
ALREADY=$(psql -tAc "SELECT EXISTS (SELECT 1 FROM frogframe_documents WHERE tenant_id = 'acme' AND doctype = 'Company' AND name = 'ACME')")
if [ "$ALREADY" = "t" ]; then
    echo "Demo sample data already seeded; skipping."
    exit 0
fi

echo "Seeding FrogFrame demo sample data (phases 1-8, templates, KPIs, dashboards)..."
for n in 1 2 3 4 5 6 7 8; do
    echo "  -> seed-phase-${n}.sql"
    psql -v ON_ERROR_STOP=1 -f "/opt/frogframe/sql/seed-phase-${n}.sql"
done

echo "  -> seed-onboarding-offboarding-templates.sql"
psql -v ON_ERROR_STOP=1 -v tenant=acme -v owner=admin -f /opt/frogframe/sql/seed-onboarding-offboarding-templates.sql

echo "  -> seed-kpi-definitions.sql"
psql -v ON_ERROR_STOP=1 -v tenant=acme -v owner=admin -f /opt/frogframe/sql/seed-kpi-definitions.sql

echo "  -> kpi_widgets_dashboards.sql"
psql -v ON_ERROR_STOP=1 -v tenant=acme -v owner=admin -f /opt/frogframe/sql/kpi_widgets_dashboards.sql

echo "Demo sample data seeding completed."
