// Layered processor illustration. All artwork is local to the portal.
export default function Chip() {
  return (
    <svg className="chip" aria-hidden="true" viewBox="0 0 460 230" fill="none">
      <defs>
        <linearGradient id="face" x1="0" x2="1" y1="0" y2=".85">
          <stop stopColor="#81d5ff" />
          <stop offset=".48" stopColor="#4589ff" />
          <stop offset="1" stopColor="#244dd8" />
        </linearGradient>
        <linearGradient id="side">
          <stop stopColor="#4589fc" />
          <stop offset=".49" stopColor="#2155e7" />
          <stop offset=".51" stopColor="#1744c8" />
          <stop offset="1" stopColor="#598bff" />
        </linearGradient>
        <pattern id="dots" width="22" height="12" patternUnits="userSpaceOnUse">
          <circle cx="1" cy="1" r="1" fill="#82adf9" />
          <circle cx="12" cy="7" r="1" fill="#82adf9" />
        </pattern>
        <path
          id="plate"
          d="M-99 -9L-15 -54Q0 -62 15 -54L99 -9Q116 0 99 9L15 54Q0 62 -15 54L-99 9Q-116 0 -99 -9Z"
        />
        <path
          id="edge"
          d="M-107.5 0V12 Q-107.5 17 -99 21 L-15 66Q0 74 15 66L99 21Q107.5 17 107.5 12V0Z"
        />
        <g id="wires" stroke="#77a6f8" strokeWidth="1.2" strokeLinejoin="round">
          <path d="M-68 3L-130 37H-180L-249 75M-50 13L-139 62H-171L-203 80M-15 21L-150 96M-77 -8L-162 -8L-225 -42M-82 0L-156 0L-217 33M-70 -18L-143 -58H-187L-246 -91M-42 -26L-170 -96M-19 -33L-115 -86V-140" />
          {[
            [-249, 75],
            [-203, 80],
            [-150, 96],
            [-225, -42],
            [-217, 33],
            [-246, -91],
            [-170, -96],
            [-115, -86],
            [-180, 37],
          ].map(([x, y]) => (
            <circle key={x} cx={x} cy={y} r="3" fill="white" />
          ))}
        </g>
      </defs>
      <rect width="460" height="230" fill="url(#dots)" opacity=".37" />
      <g transform="translate(261 122)">
        <use href="#wires" />
        <use href="#wires" transform="scale(-1 1)" />
        <use
          href="#plate"
          transform="translate(0 41) scale(1.13)"
          fill="#699dff"
          opacity=".22"
        />
        {[24, 0, -27].map((y, i) => (
          <g key={y} transform={'translate(0 ' + y + ')'}>
            <use
              href="#edge"
              fill={i === 2 ? 'url(#side)' : '#84afff'}
              stroke="#497fee"
            />
            <use
              href="#plate"
              fill={i === 2 ? 'url(#face)' : '#d6ecff'}
              stroke="white"
              strokeWidth="2"
            />
            <use
              href="#plate"
              transform="scale(.87)"
              stroke="#fff"
              opacity=".72"
            />
            {[0, 1, 2].map((x) => (
              <circle
                key={x}
                cx={-80 + x * 8}
                cy={25 + x * 4.3}
                r="2"
                fill="#d5ffff"
              />
            ))}
          </g>
        ))}
        <g
          transform="matrix(.92 .5 -.92 .5 0 -27)"
          stroke="white"
          strokeWidth="7"
          strokeLinejoin="round"
          strokeLinecap="round"
        >
          <path d="M-25 16L-12 -16L1 16M-21 6H-3M17 -16V16M10 -16H24M10 16H24" />
        </g>
        {[
          [121, -11],
          [-136, -42],
          [28, -81],
        ].map(([x, y]) => (
          <g key={x} transform={'translate(' + x + ' ' + y + ')'}>
            <path d="M0 0V45" stroke="#598bf6" strokeDasharray="3 4" />
            <path d="M0 -12L12 -6V7L0 13L-12 7V-6Z" fill="#4282fc" />
            <path d="M0 -12L12 -6L0 0L-12 -6Z" fill="#b6ecff" />
            <path d="M0 0L12 -6V7L0 13Z" fill="#2956da" />
          </g>
        ))}
      </g>
    </svg>
  )
}
