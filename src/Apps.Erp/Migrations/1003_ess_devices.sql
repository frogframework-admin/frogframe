-- ESS (Employee Self-Service): push notification devices of the mobile application.
-- One row per FCM/APNs token. A token belongs to one user at a time: registering it again after another employee logs in
-- on the same phone moves it to that user (the previous owner stops receiving pushes on this device).
CREATE TABLE ess_devices (
	tenant_id      text         NOT NULL,
	token          text         NOT NULL,
	user_id        text         NOT NULL,
	employee       text         NOT NULL,
	platform       text         NOT NULL CHECK (platform IN ('android', 'ios', 'windows')),
	app_version    text,
	device_model   text,
	registered_at  timestamptz  NOT NULL DEFAULT now(),
	last_seen_at   timestamptz  NOT NULL DEFAULT now(),
	PRIMARY KEY (tenant_id, token)
);

CREATE INDEX ix_ess_devices_user ON ess_devices (tenant_id, user_id);
