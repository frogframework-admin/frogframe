#!/bin/sh
set -eu

# Seed all sample ERP, HR/HCM, onboarding/offboarding, KPI catalog, and dashboard data once for demo environments.
# exists <doctype> <name>: "t" when the document is already there.
exists() {
    psql -tAc "SELECT EXISTS (SELECT 1 FROM frogframe_documents WHERE tenant_id = 'acme' AND doctype = '$1' AND name = '$2')"
}

# Phases added after a database was first seeded (9: HR/talent/finance samples, 10: IT service management,
# 11: case management) are applied
# once on their own, each recognised by one of its documents, so existing demo databases get them without a reset.
seed_later_phase() {
    if [ "$(exists "$2" "$3")" = "t" ]; then
        echo "  -> seed-phase-$1.sql already applied"
    else
        echo "  -> seed-phase-$1.sql"
        psql -v ON_ERROR_STOP=1 -f "/opt/frogframe/sql/seed-phase-$1.sql"
    fi
}

if [ "$(exists Company ACME)" = "t" ]; then
    echo "Demo sample data already seeded; checking for newer phases."
    seed_later_phase 9 Competency CV-INTEGRITY
    seed_later_phase 10 ITSettings ITSettings
    seed_later_phase 11 CaseSettings CaseSettings
    seed_later_phase 12 Employee EMP-0100
    exit 0
fi

echo "Seeding FrogFrame demo sample data (phases 1-12, templates, KPIs, dashboards)..."
for n in 1 2 3 4 5 6 7 8 9 10 11 12; do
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
