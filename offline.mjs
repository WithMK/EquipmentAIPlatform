// The same UI can be reviewed on a disconnected PC with no HTTP server.
import { readFileSync, writeFileSync } from 'node:fs'
const licenses = ['react', 'react-dom', 'scheduler', 'lucide-react']
  .map(
    (name) =>
      name + '\n' + readFileSync('node_modules/' + name + '/LICENSE', 'utf8'),
  )
  .join('\n')
if (process.argv.includes('--live')) {
  writeFileSync('dist-live/THIRD-PARTY.txt', licenses)
  process.exit(0)
}
const read = (path) => readFileSync('dist/' + path, 'utf8')
const html = read('index.html')
  .replace(
    /<script [^>]*src="\/ai\/([^"]+)"[^>]*><\/script>/,
    (_, path) =>
      '<script type="module">' +
      read(path).replaceAll('</script', '<\\/script') +
      '</script>',
  )
  .replace(
    /<link [^>]*href="\/ai\/([^"]+\.css)"[^>]*>/,
    (_, path) => '<style>' + read(path) + '</style>',
  )
if (
  html.includes('"/ai/assets/') ||
  !html.includes('<style>') ||
  !html.includes('<script type="module">')
) {
  throw new Error('Expected a single JS and CSS bundle')
}
writeFileSync(
  'dist/EquipmentAI-Mock.html',
  html + '\n<!--\n' + licenses + '\n-->',
)
writeFileSync('dist/THIRD-PARTY.txt', licenses)
