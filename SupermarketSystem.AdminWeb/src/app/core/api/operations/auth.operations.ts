/** ApiController.Auth */
export enum AuthOperation {
  Login = 'login',
  Refresh = 'refresh',
  Logout = 'logout',
  PublicBranches = 'branches',
  MyPermissions = 'my-permissions',
  ChangePassword = 'change-password'
}

/** ApiController.AuthSessions */
export enum AuthSessionsOperation {
  List = '',
  Revoke = '{id}/revoke'
}
