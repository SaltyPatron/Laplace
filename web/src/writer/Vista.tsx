import { useId } from 'react'

// A panoramic paper-cut set. Stable coordinates make the scene art reproducible in print.
export function Vista({ variant = 0 }: { variant?: number }) {
  const id = useId().replaceAll(':', '')
  const url = (name: string) => 'url(#' + id + name + ')'
  const tones = [
    ['#30375d', '#bf7464', '#ffc884'],
    ['#163958', '#47808a', '#dfb382'],
    ['#382d59', '#7e5984', '#ec9f75'],
  ][variant % 3]
  const noise = (n: number) => Math.abs(Math.cos(n * 12345.6))
  return (
    <svg className="vista" viewBox="0 0 900 218" preserveAspectRatio="xMidYMid slice" aria-hidden="true">
      <defs>
        <linearGradient id={id + 'sky'} x2="0" y2="1">
          {tones.map((c, i) => (
            <stop key={i} offset={[0, 0.56, 0.8][i]} stopColor={c} />
          ))}
        </linearGradient>
        <linearGradient id={id + 'veil'}>
          <stop stopColor="#10121b" stopOpacity=".96" />
          <stop offset=".63" stopColor="#10121b" stopOpacity=".04" />
        </linearGradient>
        <radialGradient id={id + 'halo'}>
          <stop stopColor="#ffdc92" stopOpacity=".65" />
          <stop offset="1" stopColor="#ffbd74" stopOpacity="0" />
        </radialGradient>
        <filter id={id + 'grain'}>
          <feTurbulence type="fractalNoise" baseFrequency=".7" numOctaves="3" stitchTiles="stitch" />
        </filter>
      </defs>
      <path fill={url('sky')} d="M0 0H900V218H0Z" />
      <circle cx="615" cy="91" r="129" fill={url('halo')} />
      <circle cx="615" cy="91" r="46" fill="#ffdfad" />
      {Array.from({ length: 45 }, (_, i) => (
        <circle key={i} cx={noise(i) * 900} cy={noise(i + 1) * 80} r={i % 7 === 2 ? 1 : 0.45} fill="#ffebd0" />
      ))}
      <g fill="#f6b891" opacity=".56">
        <path d="M325 79l88-6 22 1 43-8 47 4 68 2-94 6-20 5zM482 119l83-9 59 3 107-8 10 10-100 3zM667 55l78-7 120-24 35 12-93 14-12 5z" />
      </g>
      <path fill="#805468" d="M0 183L330 82l110 68 48-44 59 46 23-12 38 14 69-46 24 5 68-40 131 41v110H0Z" />
      <path fill="#513d59" d="M0 132L310 114l120 76 102-51 30 9 40 18 75-37 44-3 66-33 42 27 71-31v135H0Z" />
      {[0, 1].map((k) => (
        <g key={k} fill={k ? '#262339' : '#43314b'}>
          {Array.from({ length: 38 }, (_, i) => {
            const x = 310 + i * 16 + k * 7,
              y = 159 + 26 * k - noise(i + 13 * k) * 25 + Math.cos(x * 0.032) * 12,
              h = i % 5 === 1 ? 40 : 13
            return (
              <g key={i} transform={'translate(' + x + ' ' + y + ')'}>
                <path d={'M0 65V0L10 -' + h + ' 20 0V65Z'} />
                <path
                  d="M3 1v5m5-5v5m0 4v5"
                  stroke={noise(i * 3 + k) > 0.5 ? '#e79b58' : 'none'}
                  strokeWidth="2"
                />
              </g>
            )
          })}
        </g>
      ))}
      {variant % 3 === 1 ? (
        <g fill="#151c2b">
          <path d="M702 194l10-123h28l11 123M707 70V49l19-16 19 16v21z" />
          <path fill="#ffe6a4" d="M711 53h30v12h-30z" />
          <path d="M722 55L359 10v90l363-35" fill="#ffda81" opacity=".25" />
        </g>
      ) : (
        <g fill="#201e32">
          {[690, 732, 762].map((x, i) => (
            <g key={i} transform={'translate(' + x + ' ' + [99, 59, 90][i] + ')'}>
              <path d="M-13 120V0h-3L0-40 16 0h-3v120z" />
              <path d="M0-40v-13l-22 5 22 4" stroke="#211d30" strokeWidth="1" />
              <path d="M-5 6v8M2 6v8M-5 34v8" stroke="#efb076" strokeWidth="3" />
            </g>
          ))}
          <path d="M663 182V97l20 21h22v-13l27-14 27 14v-7l34 17v76z" />
          <path
            stroke="#f5a650"
            strokeWidth="3"
            d="M678 116v7m5-7v7m8 5v6m13-10v7m22-21v8m5-8v8m6-8v8m11 14v9m22-18v8"
          />
        </g>
      )}
      {Array.from({ length: 6 }, (_, i) => (
        <path
          key={i}
          fill="none"
          stroke="#261f35"
          strokeWidth="1.7"
          d={'M' + (512 + 14 * i) + ' ' + (60 + Math.sin(i) * 8 - i * 3) + 'q5 -2 9 3q1 -5 6 -6'}
        />
      ))}
      <path
        fill="#13151f"
        d="M0 100L274 95 350 175 463 166 540 189 598 189 636 202 697 209 809 182V0h91v218H0Z"
      />
      <g fill="#0e101b">
        <path d="M787 218V38l-45-38h158v218h-48V39l-18-11-14 18v172z" fillRule="evenodd" />
        <path d="M824 33L770 0h-55q78 17 79 99v111h33Z" />
        <path d="M787 60h-24v18m-4 2 5-8 7 8v18h-12Z" stroke="#141624" strokeWidth="2" fill="none" />
        <path d="M760 82h8v12h-8z" fill="#ffe390" />
        <circle cx="764" cy="87" r="28" fill={url('halo')} />
        <g transform="translate(548 124)">
          <path d="M-7 13Q-9 2 1 0Q12 3 8 18L16 24 18 44 30 72 7 65 6 75 0 75 -2 57 -6 75 -13 73 -11 64 -36 62Q-19 52 -18 26L-7 19Z" />
          <path d="M3 1q7 2 5 16l8 8 2 17" stroke="#ffc27e" strokeWidth="1.5" fill="none" />
        </g>
      </g>
      <path fill={url('veil')} d="M0 0H900V218H0Z" />
      <rect width="900" height="218" opacity=".12" filter={url('grain')} />
    </svg>
  )
}
