/** ApiController.Users */
export enum UsersOperation {
  Create = '',
  List = '',
  Update = '{userId}',
  ListRoles = 'roles',
  ResetPassword = '{userId}/reset-password'
}
