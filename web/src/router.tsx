import { useSyncExternalStore, type ComponentProps, type MouseEvent } from 'react';

const subscribe = (listener: () => void) => {
  window.addEventListener('popstate', listener);
  return () => window.removeEventListener('popstate', listener);
};

export function useLocation() {
  const location = useSyncExternalStore(subscribe, () => window.location.pathname + window.location.search);
  return new URL(location, window.location.origin);
}

export function navigate(to: string) {
  const { pathname } = window.location;
  window.history.pushState(null, '', to);
  if (window.location.pathname !== pathname) window.scrollTo(0, 0);
  window.dispatchEvent(new PopStateEvent('popstate'));
}

export function Link({ href, ...props }: ComponentProps<'a'> & { href: string }) {
  const onClick = (event: MouseEvent) => {
    if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    navigate(href);
  };
  return <a href={href} onClick={onClick} {...props} />;
}
