// Opens a session whose login leaves out what a client may: no application name, no host name, a client process id of 0 and
// no database, and writes down what the session's functions give. SqlClient always sends a name of each, so the differential tests'
// observation of a client that sends none (FunctionObservationTests.SessionAndServer.cs) runs through this, as does
// ORIGINAL_DB_NAME's of a client that names no database (FunctionObservationTests.Catalogue.cs).
//
// It is called with a folder and what to leave out, any of "app", "host", "pid" and "db", comma-separated, or "none":
//
//   node src/login.mjs <folder> app,host,pid
//
// and writes login.json in the folder: { "app", "appLength", "host", "hostLength", "hostId",
// "original", "originalLength", "error" }, each value as the
// server gave it, a NULL as null. The connection is given in HARUSPEX_DRIVER_CONFIG, the mssql config as JSON, never on the
// command line.
//
// tedious, the driver under mssql, builds the login. Its payload is changed just before it is sent: the names left out are
// removed, and a host name left out is sent as a length of 0, since tedious writes a malformed length for an empty one (the
// server closes the connection, 17832). tedious is the version mssql's lock pins.
import { writeFile } from 'node:fs/promises'
import { createRequire } from 'node:module'
import path from 'node:path'

const require = createRequire(import.meta.url)
const tediousMain = require.resolve('tedious')
const { Connection, Request } = require(tediousMain)
const Login7Payload = require(path.join(path.dirname(tediousMain), 'login7-payload.js'))

const [folder, leftOut] = process.argv.slice(2)
const leaves = new Set(leftOut === 'none' ? [] : leftOut.split(','))
const config = JSON.parse(process.env.HARUSPEX_DRIVER_CONFIG)

// The fixed part of a login: cchHostName, the host name's length in characters, is at byte 38.
const hostNameLength = 38
const build = Login7Payload.prototype.toBuffer
Login7Payload.prototype.toBuffer = function () {
  if (leaves.has('app')) this.appName = undefined
  if (leaves.has('pid')) this.clientPid = 0
  if (leaves.has('host')) this.hostname = 'x'
  if (leaves.has('db')) this.database = undefined
  const buffer = build.call(this)
  // The one character written is left where it is, named by no field.
  if (leaves.has('host')) buffer.writeUInt16LE(0, hostNameLength)
  return buffer
}

const observed = await new Promise((resolve) => {
  const connection = new Connection({
    server: config.server,
    authentication: { type: 'default', options: { userName: config.user, password: config.password } },
    options: {
      port: config.port,
      database: config.database,
      encrypt: config.options.encrypt,
      trustServerCertificate: config.options.trustServerCertificate,
    },
  })
  connection.on('connect', (error) => {
    if (error) {
      resolve({ error: error.message })
      return
    }
    let row = null
    const request = new Request(
      'SELECT APP_NAME() AS app, DATALENGTH(APP_NAME()) AS appLength, HOST_NAME() AS host, DATALENGTH(HOST_NAME()) AS hostLength, HOST_ID() AS hostId,'
        + ' ORIGINAL_DB_NAME() AS original, DATALENGTH(ORIGINAL_DB_NAME()) AS originalLength;',
      (failure) => {
        connection.close()
        resolve(failure ? { error: failure.message } : row)
      },
    )
    request.on('row', (columns) => {
      row = Object.fromEntries(columns.map((c) => [c.metadata.colName, c.value]))
    })
    connection.execSql(request)
  })
  connection.connect()
})

await writeFile(path.join(folder, 'login.json'), JSON.stringify(observed))
