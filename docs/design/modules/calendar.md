# Calendar
References: `calendar`, `calendar-week`; design v0.2. F046–F050.
Day agenda, upcoming summary and week overview include all-day and recurring
events with correct configured-timezone/DST handling. F047 implements the
fixture views against the shared foundation. Event detail is only included
where supported by an approved feature and authorised data; do not infer a new
feature from the mock. Calendar access remains read-only. Preserve empty,
stale, unavailable and error states independently from other modules.
F047 explicitly includes encoder scrolling through shared backend actions;
broader contextual mapping conventions retain the F069 approval gate. Tests
use synthetic events.
