/** ApiController.Search */
export enum SearchOperation {
  Search = ''
}

/** ApiController.Passkeys - الدخول بالبصمة. */
export enum PasskeysOperation {
  List = '',
  Register = '',
  RegisterOptions = 'options',
  Delete = '{id}',
  LoginOptions = 'login/options',
  Login = 'login'
}
