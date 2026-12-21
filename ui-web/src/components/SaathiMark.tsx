interface Props {
  size?: number;
}

export function SaathiMark({size = 24}: Props) {
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 64 64"
      fill="none"
      role="img"
      aria-label="Saathi"
      style={{display: 'block', flexShrink: 0}}>
      <path
        d="M44.32 50.85A23 23 0 1 1 53.78 39.46"
        stroke="currentColor"
        strokeWidth="5.5"
        strokeLinecap="butt"
      />
      <path
        d="M27.32 19.86A13 13 0 1 1 19.22 29.74"
        stroke="currentColor"
        strokeWidth="5.5"
        strokeLinecap="butt"
      />
      <circle cx="32" cy="32" r="4.5" fill="var(--color-accent)" />
    </svg>
  );
}
