import {
  Button,
  Card,
  HazardStripe,
  IconAlert,
  IconLock,
  PinPad,
  SectionHeading,
  UnderdomeLogo,
} from '@underdome/design-system';
import { useEffect, useState } from 'react';
import { getOperators } from '../../api/authApi';
import type { LoginOperatorSummary } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { useAuth } from '../../state/useAuth';
import './LoginScreen.css';

export function LoginScreen() {
  const { login, lockReason, clearLockReason } = useAuth();
  const [operators, setOperators] = useState<LoginOperatorSummary[]>([]);
  const [loadingOperators, setLoadingOperators] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [selectedOperatorId, setSelectedOperatorId] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [lockoutSeconds, setLockoutSeconds] = useState(0);
  const [pinResetKey, setPinResetKey] = useState(0);
  const [reloadToken, setReloadToken] = useState(0);

  useEffect(() => {
    const controller = new AbortController();

    void getOperators(controller.signal)
      .then((list) => {
        if (controller.signal.aborted) {
          return;
        }
        setOperators(list);
        const first = list[0];
        if (list.length === 1 && first !== undefined) {
          setSelectedOperatorId(first.id);
        }
        setLoadingOperators(false);
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted) {
          return;
        }
        setLoadError(
          err instanceof ApiError && err.status === 0 ? it.errors.network : it.errors.generic,
        );
        setLoadingOperators(false);
      });

    return () => {
      controller.abort();
    };
  }, [reloadToken]);

  const handleRetryLoad = () => {
    setLoadingOperators(true);
    setLoadError(null);
    setReloadToken((token) => token + 1);
  };

  useEffect(() => {
    if (lockoutSeconds <= 0) {
      return;
    }
    const timer = setInterval(() => {
      setLockoutSeconds((current) => (current <= 1 ? 0 : current - 1));
    }, 1000);
    return () => {
      clearInterval(timer);
    };
  }, [lockoutSeconds]);

  const handleSelectOperator = (operatorId: string) => {
    setSelectedOperatorId(operatorId);
    setErrorMessage(null);
    setLockoutSeconds(0);
    setPinResetKey((key) => key + 1);
    if (lockReason !== null) {
      clearLockReason();
    }
  };

  const handlePinSubmit = (pin: string) => {
    if (selectedOperatorId === null || submitting || lockoutSeconds > 0) {
      return;
    }

    setSubmitting(true);
    setErrorMessage(null);

    void login(selectedOperatorId, pin)
      .catch((err: unknown) => {
        setPinResetKey((key) => key + 1);
        if (err instanceof ApiError) {
          if (err.status === 401) {
            setErrorMessage(it.errors.invalidPin);
          } else if (err.status === 423) {
            const retryAfter = err.retryAfterSeconds ?? 60;
            setLockoutSeconds(retryAfter);
            setErrorMessage(null);
          } else if (err.status === 429) {
            setErrorMessage(it.errors.rateLimited);
          } else if (err.status === 0) {
            setErrorMessage(it.errors.network);
          } else {
            setErrorMessage(err.detail ?? it.errors.generic);
          }
        } else {
          setErrorMessage(it.errors.generic);
        }
      })
      .finally(() => {
        setSubmitting(false);
      });
  };

  const selectedOperator = operators.find((op) => op.id === selectedOperatorId) ?? null;
  const activeErrorText = lockoutSeconds > 0 ? it.errors.lockedOut(lockoutSeconds) : errorMessage;

  return (
    <div className="login-screen">
      <div className="login-screen__top-bar">
        <HazardStripe size="sm" />
      </div>

      <main className="login-screen__main">
        <div className="login-screen__brand">
          <UnderdomeLogo variant="login" alt={it.logoAlt} />
          <h1 className="login-screen__title">{it.appTitle}</h1>
        </div>

        {lockReason !== null ? (
          <div className="login-screen__banner login-screen__banner--warning" role="status">
            <IconLock size={20} />
            <span>
              {lockReason === 'inactivity'
                ? it.login.inactivityBanner
                : lockReason === 'manual'
                  ? it.login.manualLockBanner
                  : it.login.sessionExpiredBanner}
            </span>
          </div>
        ) : null}

        <Card border="standard" topBarTone="accent" padded className="login-screen__card">
          <SectionHeading level="h2" glow className="login-screen__card-heading">
            {it.login.heading}
          </SectionHeading>

          {loadingOperators ? (
            <p className="login-screen__status" role="status">
              {it.login.loadingOperators}
            </p>
          ) : loadError !== null ? (
            <div className="login-screen__empty">
              <div className="login-screen__banner login-screen__banner--error" role="alert">
                <IconAlert size={20} />
                <span>{loadError}</span>
              </div>
              <Button variant="secondary" onClick={handleRetryLoad}>
                {it.login.retryLoad}
              </Button>
            </div>
          ) : operators.length === 0 ? (
            <div className="login-screen__empty">
              <p className="login-screen__empty-title">{it.login.emptyTitle}</p>
              <p className="login-screen__empty-body">{it.login.emptyBody}</p>
              <pre className="login-screen__cli">
                <code>{it.login.emptyCliCommand}</code>
              </pre>
              <Button variant="secondary" onClick={handleRetryLoad}>
                {it.login.retryLoad}
              </Button>
            </div>
          ) : (
            <div className="login-screen__content">
              <p className="login-screen__prompt">{it.login.selectOperatorPrompt}</p>

              <div
                className="login-screen__operators"
                role="group"
                aria-label={it.login.operatorsGroupLabel}
              >
                {operators.map((op) => {
                  const isSelected = op.id === selectedOperatorId;
                  return (
                    <button
                      key={op.id}
                      type="button"
                      className={
                        isSelected
                          ? 'login-screen__operator login-screen__operator--selected'
                          : 'login-screen__operator'
                      }
                      aria-pressed={isSelected}
                      disabled={submitting}
                      onClick={() => {
                        handleSelectOperator(op.id);
                      }}
                    >
                      {op.name}
                    </button>
                  );
                })}
              </div>

              {selectedOperator !== null ? (
                <p className="login-screen__selected">
                  {it.login.selectedOperatorLabel(selectedOperator.name)}
                </p>
              ) : null}

              {activeErrorText !== null ? (
                <div className="login-screen__banner login-screen__banner--error" role="alert">
                  <IconAlert size={20} />
                  <span>{activeErrorText}</span>
                </div>
              ) : null}

              <div className="login-screen__pinpad-wrap">
                <PinPad
                  minLength={4}
                  maxLength={8}
                  resetKey={pinResetKey}
                  disabled={selectedOperatorId === null || submitting || lockoutSeconds > 0}
                  labels={it.login.pinPad}
                  onSubmit={handlePinSubmit}
                />
              </div>

              {submitting ? (
                <p className="login-screen__status" role="status">
                  {it.login.submitting}
                </p>
              ) : null}
            </div>
          )}
        </Card>
      </main>
    </div>
  );
}
